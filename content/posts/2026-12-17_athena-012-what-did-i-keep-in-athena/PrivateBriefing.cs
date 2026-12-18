using System.Globalization;
using System.Text;

namespace Athena;

// Presentation only: no SDK session, transcript, persistence or logging dependencies.
internal sealed class PrivateBriefing(SearchDay day)
{
    public string Format(Coverage[] feeds)
    {
        var tomorrow = day.Day.AddDays(1);
        var start = day.Midnight(tomorrow);
        var end = day.Midnight(tomorrow.AddDays(1));
        var output = new StringBuilder($"Tomorrow · {tomorrow:dddd, MMMM d} · {day.Zone.Id}\n");
        foreach (var feed in feeds.Where(f => f.Warning is not null))
            output.AppendLine($"{Clean(feed.Source)} · {feed.Feed} incomplete: {feed.Warning}");

        var meetings = feeds.Where(f => f.Feed == Feed.Tomorrow)
            .SelectMany(f => f.Hits.Select(h => (Source: Clean(f.Source), Item: h)))
            .Where(row => row.Item.Start < end && row.Item.End > start)
            .OrderBy(row => row.Item.Start).ToArray();
        var partial = feeds.Any(f => f.Feed == Feed.Tomorrow && f.Warning is not null);
        output.AppendLine(partial ? "\nCalendar · incomplete coverage" : $"\nCalendar · {meetings.Length} found");
        DateTimeOffset? busyUntil = null;
        foreach (var (source, item) in meetings)
        {
            var finish = item.End!.Value;
            var when = item.AllDay ? "All day" : $"{Local(item.Start):MM-dd HH:mm}–{Local(finish):MM-dd HH:mm}";
            var conflict = !item.AllDay && item.Start < busyUntil ? "Overlap · " : "";
            output.AppendLine($"{conflict}{when} · {Clean(item.Subject)} · {source}");
            if (!item.AllDay && (busyUntil is null || finish > busyUntil))
                busyUntil = finish;
        }
        foreach (var mail in feeds.Where(f => f.Feed == Feed.Unread))
        {
            if (mail.Hits.Length == 0 && mail.Warning is not null)
                continue;
            output.AppendLine($"\n{Clean(mail.Source)} · {mail.Hits.Length} unread matches found · latest 10");
            foreach (var item in mail.Hits.OrderByDescending(h => h.Start).Take(10))
                output.AppendLine($"{Local(item.Start):MM-dd HH:mm} · {Clean(item.Subject)}");
        }
        return output.ToString().TrimEnd();
    }

    private DateTimeOffset Local(DateTimeOffset instant) => TimeZoneInfo.ConvertTime(instant, day.Zone);

    private string Clean(string value) => string.Concat(value.EnumerateRunes().Take(180)
        .Select(r => Rune.GetUnicodeCategory(r) is UnicodeCategory.Format or UnicodeCategory.Control
            or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator ? " " : r.ToString()));
}
