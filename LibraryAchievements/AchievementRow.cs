using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management.Automation;
using System.Text.RegularExpressions;

namespace LibraryAchievements
{
    public sealed class AchievementRow
    {
        public string Name { get; private set; }
        public string Description { get; private set; }
        public bool Unlocked { get; private set; }
        public string Stamp { get; private set; }
        public string Symbol { get { return Unlocked ? "\uE735" : "\uE72E"; } }
        public string Section { get; private set; }
        public string ImageUri { get; private set; }
        long time;

        static string Field(PSObject row, string name)
        {
            var field = row.Properties[name];
            return field == null ? "" : Convert.ToString(field.Value);
        }

        static string Artwork(string value, string app, string modulePath)
        {
            // Accept Steam's bare filenames and its CDN URLs. Rebuild the URL from the validated identifiers.
            var match = Regex.Match(value, @"^(?:https?://[^/]+/(?:steamcommunity/public|community_assets)/images/apps/([0-9]+)/)?([a-fA-F0-9]{40}\.(?:jpg|png))$", RegexOptions.IgnoreCase);
            if (!match.Success) return null;
            if (match.Groups[1].Success) app = match.Groups[1].Value;
            if (!Regex.IsMatch(app, @"^[1-9][0-9]{0,9}$")) return null;
            string file = match.Groups[2].Value.ToLowerInvariant();
            string local = Path.Combine(Path.GetDirectoryName(modulePath), "Artwork", app, file);
            if (File.Exists(local)) return new Uri(local).AbsoluteUri;
            return "https://shared.steamstatic.com/community_assets/images/apps/" + app + "/" + file;
        }

        internal static AchievementRow[] From(PSObject record, string modulePath)
        {
            var data = record == null ? null : record.Properties["rows"];
            var values = data == null ? null : data.Value as IEnumerable;
            if (values == null) return new AchievementRow[0];
            var rows = new List<AchievementRow>();
            foreach (object value in values)
            {
                var raw = PSObject.AsPSObject(value);
                var row = new AchievementRow();
                row.Unlocked = Convert.ToBoolean(raw.Properties["Achieved"].Value);
                bool hidden = !row.Unlocked && Field(raw, "hidden") == "1";
                row.Name = hidden ? "Hidden achievement" : Field(raw, "displayName");
                if (row.Name.Length == 0) row.Name = Field(raw, "name");
                row.Description = hidden ? "" : Field(raw, "description");
                long.TryParse(Field(raw, "UnlockTime"), out row.time);
                row.Stamp = row.Unlocked ? "Unlocked" : "Locked";
                if (row.Unlocked && row.time > 0 && row.time <= 253402300799L)
                    row.Stamp += " " + DateTimeOffset.FromUnixTimeSeconds(row.time).LocalDateTime.ToString("MMM d, yyyy, HH:mm");
                string icon = Field(raw, row.Unlocked ? "icon" : "icongray");
                if (!hidden && icon.Length == 0) icon = Field(raw, "icon");
                if (!hidden) row.ImageUri = Artwork(icon, Field(record, "appId"), modulePath);
                row.Section = "";
                rows.Add(row);
            }
            var sorted = rows.OrderByDescending(r => r.Unlocked).ThenByDescending(r => r.Unlocked ? r.time : 0)
                .ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
            return sorted;
        }

        internal static void SetSections(AchievementRow[] rows)
        {
            foreach (var row in rows) row.Section = "";
            foreach (var group in rows.GroupBy(r => r.Unlocked))
                group.First().Section = (group.Key ? "UNLOCKED ACHIEVEMENTS" : "LOCKED ACHIEVEMENTS") + " (" + group.Count() + ")";
        }
    }
}
