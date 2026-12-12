using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Advanced_Combat_Tracker;

namespace ActVoicevox
{
    // No compile-time dependency on FFXIV_ACT_Plugin. Read only its public combatant snapshot.
    internal static class PartyHealth
    {
        internal static bool AllDead(FormActMain host, uint victim, HashSet<uint> roster)
        {
            foreach (var plugin in host.ActPlugins)
            {
                var obj = plugin.pluginObj;
                if (obj == null || obj.GetType().FullName != "FFXIV_ACT_Plugin.FFXIV_ACT_Plugin" ||
                    (plugin.cbEnabled != null && !plugin.cbEnabled.Checked)) continue;
                var property = obj.GetType().GetProperty("DataRepository");
                if (property == null) return false;
                var repository = property.GetValue(obj);
                if (repository == null) return false;
                var type = property.PropertyType;
                var player = type.GetMethod("GetCurrentPlayerID");
                var getList = type.GetMethod("GetCombatantList");
                if (player == null || getList == null) return false;
                uint id = (uint)player.Invoke(repository, null);
                return AllDead(id, victim, roster, (IEnumerable)getList.Invoke(repository, null));
            }
            return false;
        }

        internal static bool AllDead(uint player, uint victim, HashSet<uint> roster, IEnumerable combatants)
        {
            if (player == 0 || combatants == null || (roster != null &&
                (!roster.Contains(player) || !roster.Contains(victim)))) return false;
            var seen = new HashSet<uint>();
            PropertyInfo id = null, party = null, hp = null, max = null;
            foreach (var actor in combatants)
            {
                if (actor == null) continue;
                if (id == null)
                {
                    var type = actor.GetType();
                    id = type.GetProperty("ID");
                    party = type.GetProperty("PartyType");
                    hp = type.GetProperty("CurrentHP");
                    max = type.GetProperty("MaxHP");
                    if (id == null || party == null || hp == null || max == null) return false;
                }
                uint member = (uint)id.GetValue(actor);
                if (member >> 28 != 1) continue;
                bool inParty = member == player || party.GetValue(actor).ToString() == "Party";
                if (roster != null && roster.Contains(member) != inParty) return false;
                if (!inParty) continue;
                if ((uint)max.GetValue(actor) == 0 || (uint)hp.GetValue(actor) != 0) return false;
                seen.Add(member);
            }
            // A lone visible player can also be a party with missing data.
            return seen.Contains(player) && seen.Contains(victim) &&
                (roster != null ? seen.SetEquals(roster) : seen.Count > 1);
        }
    }

    internal sealed class WipeMonitor : IDisposable
    {
        private readonly FormActMain host;
        private readonly CancellationTokenSource cancel = new CancellationTokenSource();
        private readonly Action<Action> dispatch;
        private readonly Action end;
        private readonly Func<uint, HashSet<uint>, bool> allDead;
        private readonly int delay;
        private volatile HashSet<uint> party;
        private Stopwatch lastEnd;

        // FFXIV ACT parsed lines have hexadecimal types. Raw network lines use decimal types.
        // Anchor at the beginning so a chat message containing a log snippet cannot end combat.
        private static readonly Regex Event = new Regex(
            @"^(?:\[\d{2}:\d{2}:\d{2}\.\d{3}\]\s*)?(?:" +
            @"(?:(?:(?:Director|ActorControl)\s+)?21:|33\|[^|]*\|)[0-9a-f]{8}[:|](?:40000005|4000000F)(?:[:|]|$)|" +
            @"(?:(?:Death\s+)?19:|25\|[^|]*\|)(?<dead>1[0-9a-f]{7})(?:[:|]|$)|" +
            @"(?:(?:PartyList\s+)?0B:|11\|[^|]*\|)(?<members>.*))",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        internal WipeMonitor(FormActMain host) : this(host, action => host.BeginInvoke(action),
            () => host.EndCombat(true), (id, roster) => PartyHealth.AllDead(host, id, roster), 1000) { }

        internal WipeMonitor(FormActMain host, Action<Action> dispatch, Action end,
            Func<uint, HashSet<uint>, bool> allDead, int delay)
        {
            this.host = host;
            this.dispatch = dispatch;
            this.end = end;
            this.allDead = allDead;
            this.delay = delay;
            host.OnLogLineRead += Read;
        }

        private static Match Parse(string line)
        {
            if (string.IsNullOrEmpty(line)) return Match.Empty;
            int offset = line[0] == '[' ? 14 : 0;
            while (offset < line.Length && line[offset] == ' ') offset++;
            if (line.Length < offset + 3) return Match.Empty;
            char first = line[offset], second = line[offset + 1], third = line[offset + 2];
            if (third == '|' && !((first == '1' && second == '1') || (first == '2' && second == '5') ||
                (first == '3' && second == '3'))) return Match.Empty;
            if (third != '|' && third != ':' && first != 'D' && first != 'P' && first != 'A')
                return Match.Empty;
            return Event.Match(line);
        }

        private static HashSet<uint> Roster(string data)
        {
            var fields = data.Split(':', '|');
            int count;
            var ids = new HashSet<uint>();
            if (!int.TryParse(fields[0], out count) || count < 1 || count > 8 || fields.Length <= count)
                return ids;
            for (int i = 1; i <= count; i++)
            {
                uint id;
                if (!uint.TryParse(fields[i], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out id) ||
                    id >> 28 != 1 || !ids.Add(id)) return new HashSet<uint>();
            }
            return ids;
        }

        internal void Read(bool import, LogLineEventArgs args)
        {
            if (import || cancel.IsCancellationRequested || args == null) return;
            var match = Parse(args.logLine);
            if (!match.Success && args.originalLogLine != args.logLine) match = Parse(args.originalLogLine);
            if (!match.Success) return;
            if (match.Groups["members"].Success)
            {
                party = Roster(match.Groups["members"].Value);
                return;
            }
            if (!host.InCombat || host.ActiveZone == null) return;
            var encounter = host.ActiveZone.ActiveEncounter;
            if (encounter == null) return;
            uint victim = match.Groups["dead"].Success ?
                uint.Parse(match.Groups["dead"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture) : 0;
            var roster = party;
            if (victim != 0 && roster != null && !roster.Contains(victim)) return;
            Schedule(encounter, victim, roster);
        }

        private async void Schedule(EncounterData encounter, uint victim, HashSet<uint> roster)
        {
            try
            {
                await Task.Delay(delay, cancel.Token).ConfigureAwait(false);
                if (cancel.IsCancellationRequested) return;
                dispatch(() =>
                {
                    if (cancel.IsCancellationRequested || !host.InCombat || host.ActiveZone == null ||
                        host.ActiveZone.ActiveEncounter != encounter ||
                        (lastEnd != null && lastEnd.ElapsedMilliseconds < 10000)) return;
                    try
                    {
                        if (victim != 0 && (party != roster || !allDead(victim, roster))) return;
                        end();
                        lastEnd = Stopwatch.StartNew();
                    }
                    catch (Exception ex) { host.WriteExceptionLog(ex, "ActVoicevox / End Encounter"); }
                });
            }
            catch (OperationCanceledException) { }
            catch (InvalidOperationException) { } // ACT window is shutting down.
        }

        public void Dispose()
        {
            host.OnLogLineRead -= Read;
            cancel.Cancel();
        }
    }
}
