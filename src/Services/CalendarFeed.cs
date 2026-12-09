using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using KanbanDashboard.Models;

namespace KanbanDashboard.Services
{
    /// <summary>
    /// Imports an iCalendar (.ics) feed as board tasks. Each event is matched to its task by the
    /// event's UID, so syncing again never adds an event twice: it only adds new events, refreshes
    /// changed ones and removes upcoming ones that were cancelled.
    /// </summary>
    public static class CalendarFeed
    {
        public sealed class Event
        {
            public string    Uid;
            public string    Summary     = "";
            public string    Description = "";
            public string    Location    = "";
            public DateTime  Start;            // local time
            public DateTime? End;              // local time
            public bool      Cancelled;
            public string    Category    = "";

            /// <summary>
            /// Fingerprint of what the task shows (title, times, description, location). Feeds
            /// cannot be trusted to bump LAST-MODIFIED, and DTSTAMP/SEQUENCE change on every
            /// download, so changes are detected from the content itself.
            /// </summary>
            public string Stamp
            {
                get
                {
                    var key = string.Join("\u001F", Summary, Start.ToString("O"), End?.ToString("O") ?? "",
                                          Description, Location);
                    var hash = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(key));
                    return StampPrefix + Convert.ToHexString(hash, 0, 12);
                }
            }
        }

        /// <summary>Marks stamps made by content hashing (older versions stored LAST-MODIFIED).</summary>
        private const string StampPrefix = "h1:";

        public sealed class Result
        {
            public int Added, Updated, Removed;
            public string Summary =>
                Added + Updated + Removed == 0 ? "Up to date"
                : string.Join(", ", new[]
                  {
                      Added   > 0 ? $"{Added} new"         : null,
                      Updated > 0 ? $"{Updated} updated"   : null,
                      Removed > 0 ? $"{Removed} cancelled" : null
                  }.Where(s => s != null));
        }

        // Created on first sync only, then reused (one connection pool for the app's lifetime).
        private static HttpClient _http;

        public static async Task<string> DownloadAsync(string url)
        {
            _http ??= new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("KanbanDashboard/1.1");
            using var response = await _http.SendAsync(request).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            var text = Encoding.UTF8.GetString(bytes);
            if (!text.TrimStart('﻿', ' ', '\r', '\n').StartsWith("BEGIN:VCALENDAR", StringComparison.OrdinalIgnoreCase))
                throw new FormatException("The address did not return a calendar (.ics) file.");
            return text;
        }

        // ---- parsing ---------------------------------------------------------------------------

        public static List<Event> Parse(string ics)
        {
            var events = new List<Event>();
            Event current = null;

            foreach (var line in Unfold(ics))
            {
                int colon = IndexOfValueColon(line);
                if (colon < 0) continue;
                string head  = line[..colon];
                string value = line[(colon + 1)..];
                string name  = head.Split(';')[0].ToUpperInvariant();

                if (name == "BEGIN" && value.Equals("VEVENT", StringComparison.OrdinalIgnoreCase)) { current = new Event(); continue; }
                if (name == "END"   && value.Equals("VEVENT", StringComparison.OrdinalIgnoreCase))
                {
                    if (current?.Uid != null && current.Start != default) events.Add(current);
                    current = null;
                    continue;
                }
                if (current == null) continue;

                switch (name)
                {
                    case "UID":           current.Uid = value.Trim(); break;
                    case "SUMMARY":       current.Summary = Unescape(value).Trim(); break;
                    case "DESCRIPTION":   current.Description = Unescape(value).Trim(); break;
                    case "LOCATION":      current.Location = Unescape(value).Trim(); break;
                    case "DTSTART":       current.Start = ParseDate(head, value); break;
                    case "DTEND":         current.End = ParseDate(head, value); break;
                    case "CATEGORIES":    current.Category = Unescape(value).Trim(); break;
                    case "STATUS":        current.Cancelled = value.Trim().Equals("CANCELLED", StringComparison.OrdinalIgnoreCase); break;
                }
            }
            return events;
        }

        // Long lines continue on the next line, which starts with a space or tab.
        private static IEnumerable<string> Unfold(string ics)
        {
            var sb = new StringBuilder();
            foreach (var raw in ics.Replace("\r\n", "\n").Split('\n'))
            {
                if (raw.Length > 0 && (raw[0] == ' ' || raw[0] == '\t'))
                {
                    sb.Append(raw, 1, raw.Length - 1);
                    continue;
                }
                if (sb.Length > 0) yield return sb.ToString();
                sb.Clear().Append(raw.TrimEnd('\r'));
            }
            if (sb.Length > 0) yield return sb.ToString();
        }

        // The first colon not inside a quoted parameter value.
        private static int IndexOfValueColon(string line)
        {
            bool quoted = false;
            for (int i = 0; i < line.Length; i++)
            {
                if (line[i] == '"') quoted = !quoted;
                else if (line[i] == ':' && !quoted) return i;
            }
            return -1;
        }

        private static string Unescape(string s) =>
            s.Replace("\\n", "\n").Replace("\\N", "\n").Replace("\\,", ",").Replace("\\;", ";").Replace("\\\\", "\\");

        /// <summary>Handles UTC ("...Z"), TZID=Area/City, floating local time and all-day dates.</summary>
        private static DateTime ParseDate(string head, string value)
        {
            value = value.Trim();
            if (value.Length == 8 && DateTime.TryParseExact(value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
                return day.AddHours(23).AddMinutes(59);  // all-day: due by the end of that day

            bool utc = value.EndsWith("Z", StringComparison.OrdinalIgnoreCase);
            var raw = DateTime.ParseExact(value.TrimEnd('Z', 'z'), new[] { "yyyyMMdd'T'HHmmss", "yyyyMMdd'T'HHmm" },
                                          CultureInfo.InvariantCulture, DateTimeStyles.None);
            if (utc)
                return DateTime.SpecifyKind(raw, DateTimeKind.Utc).ToLocalTime();

            var tzid = head.Split(';').Select(p => p.Split('=', 2))
                           .FirstOrDefault(kv => kv.Length == 2 && kv[0].Equals("TZID", StringComparison.OrdinalIgnoreCase))?[1].Trim('"');
            if (tzid != null)
            {
                try
                {
                    var zone = TimeZoneInfo.FindSystemTimeZoneById(tzid);
                    return TimeZoneInfo.ConvertTime(raw, zone, TimeZoneInfo.Local);
                }
                catch (Exception) { /* unknown zone: treat as local time */ }
            }
            return raw;
        }

        // ---- merging ---------------------------------------------------------------------------

        /// <summary>
        /// Brings the board in line with the feed. Events that already ended are not added (so an
        /// old semester does not flood the board); tasks you completed are never changed back.
        /// </summary>
        public const string FeedSource = "feed";

        /// <summary>Source name for an imported file: the file name, so a re-downloaded copy of the
        /// same plan still updates the tasks it created.</summary>
        public static string FileSource(string path) => "file:" + System.IO.Path.GetFileName(path).ToLowerInvariant();

        public static Result Merge(List<TaskItem> tasks, IReadOnlyList<Event> events, DateTime now,
                                   ICollection<string> dismissed = null, string source = FeedSource)
        {
            var result = new Result();
            // Only this calendar's tasks are matched, updated or removed.
            var byUid  = tasks.Where(t => t.ExternalId != null && (t.ExternalSource ?? FeedSource) == source)
                              .GroupBy(t => t.ExternalId).ToDictionary(g => g.Key, g => g.First());
            foreach (var t in byUid.Values) t.ExternalSource = source;
            var inFeed = new HashSet<string>();

            foreach (var ev in events)
            {
                inFeed.Add(ev.Uid);
                byUid.TryGetValue(ev.Uid, out var task);

                if (ev.Cancelled)
                {
                    if (task != null && !task.IsCompleted) { tasks.Remove(task); result.Removed++; }
                    continue;
                }

                if (task == null)
                {
                    if ((ev.End ?? ev.Start) <= now) continue;          // already over
                    if (dismissed?.Contains(ev.Uid) == true) continue;  // you deleted it
                    tasks.Add(new TaskItem
                    {
                        Title         = Title(ev),
                        Description   = Description(ev),
                        DueAt          = ev.Start,
                        // CATEGORIES may name a column; DeadlineService still moves it up as the time nears.
                        Column         = ColumnFor(ev.Category),
                        ExternalId     = ev.Uid,
                        ExternalSource = source,
                        ExternalStamp  = ev.Stamp
                    });
                    result.Added++;
                }
                else if (task.ExternalStamp?.StartsWith(StampPrefix) != true)
                {
                    // Imported by an older version (LAST-MODIFIED stamp): adopt the new fingerprint
                    // without rewriting the task, so your own edits are not overwritten by the upgrade.
                    task.ExternalStamp = ev.Stamp;
                }
                else if (task.ExternalStamp != ev.Stamp && !task.IsCompleted)
                {
                    // Changed on the LMS (new time, title, link). Unchanged events keep your own edits.
                    task.Title         = Title(ev);
                    task.Description   = Description(ev);
                    task.DueAt         = ev.Start;
                    task.ExternalStamp = ev.Stamp;
                    result.Updated++;
                }
            }

            // An upcoming event that vanished from the feed was cancelled; past ones simply aged out.
            foreach (var task in byUid.Values)
            {
                if (inFeed.Contains(task.ExternalId) || task.IsCompleted || !(task.DueAt > now)) continue;
                tasks.Remove(task);
                result.Removed++;
            }
            return result;
        }

        private static BoardColumn ColumnFor(string category)
        {
            foreach (var name in (category ?? "").Split(','))
                if (Enum.TryParse<BoardColumn>(name.Trim(), ignoreCase: true, out var column) && column != BoardColumn.Done)
                    return column;
            return BoardColumn.Chill;
        }

        private static string Title(Event ev) => ev.Summary.Length > 0 ? ev.Summary : "(untitled event)";

        private static string Description(Event ev)
        {
            var parts = new List<string>();
            if (ev.End.HasValue) parts.Add($"{ev.Start:HH:mm} – {ev.End.Value:HH:mm}");
            if (ev.Description.Length > 0) parts.Add(ev.Description);
            else if (ev.Location.Length > 0) parts.Add(ev.Location);
            return string.Join("\n", parts);
        }
    }
}
