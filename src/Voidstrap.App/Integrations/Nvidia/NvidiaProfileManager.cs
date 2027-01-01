using System.ComponentModel;

namespace Voidstrap.Integrations.Nvidia;

public static class NvidiaProfileManager
{
    private const int MaxFailuresShown = 8;

    private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(5);

    private sealed record Change(string Profile, uint Id, NvidiaValue? Value)
    {
        [JsonIgnore]
        public NvidiaValue? Previous { get; init; }

        [JsonIgnore]
        public bool Reverts { get; init; }

        [JsonIgnore]
        public string Name { get; init; } = "";

        [JsonIgnore]
        public NvStatus Status { get; set; }
    }

    private sealed class AppliedSetting
    {
        public string Profile { get; set; } = "";
        public uint Id { get; set; }
        public NvidiaValue? Original { get; set; }
        public NvidiaValue Value { get; set; } = NvidiaValue.Dword(0);
    }

    private static string LedgerPath => Path.Combine(Paths.NipProfiles, "AppliedSettings.json");

    public static Task<NvidiaApplyResult> ApplyAsync(IEnumerable<NvidiaEditorEntry> entries)
    {
        List<NvidiaEditorEntry> snapshot = [.. entries.Select(entry => entry.Clone())];
        return Task.Run(() => Guard(() => Apply(snapshot)));
    }

    public static Task<NvidiaApplyResult> ResetAsync() => Task.Run(() => Guard(Reset));

    public static Task<NvidiaApplyResult> RestoreForUninstallAsync() => Task.Run(() => Guard(RestoreForUninstall));

    public static bool RunElevatedChanges(string? path)
    {
        const string LOG_IDENT = "NvidiaProfileManager::RunElevatedChanges";
        try
        {
            List<Change> changes = JsonSerializer.Deserialize<List<Change>>(File.ReadAllText(path ?? "")) ?? [];
            using NvidiaDriverSession session = new();
            Write(session, changes);
            App.Logger.WriteLine(LOG_IDENT, "Wrote " + changes.Count(change => change.Status == NvStatus.Ok) + " of " + changes.Count + " NVIDIA settings");
            return changes.TrueForAll(change => change.Status == NvStatus.Ok);
        }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
            return false;
        }
    }

    private static NvidiaApplyResult Guard(Func<NvidiaApplyResult> action)
    {
        const string LOG_IDENT = "NvidiaProfileManager::Guard";
        try
        {
            using InterProcessLock operation = new("NvidiaSettings", LockTimeout);
            if (!operation.IsAcquired)
                throw new TimeoutException("Another NVIDIA settings change is still running");
            NvidiaApplyResult result = action();
            App.Logger.WriteLine(LOG_IDENT, result.Message);
            return result;
        }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
            return new NvidiaApplyResult(false, string.Format(Strings.Nvidia_Unavailable, ex.Message));
        }
    }

    private static NvidiaApplyResult Apply(List<NvidiaEditorEntry> entries)
    {
        List<string> failures = [];
        Dictionary<uint, (string Name, NvidiaValue Value)> wanted = [];
        foreach (NvidiaEditorEntry entry in entries)
        {
            if (NvidiaNip.TryParseId(entry.SettingId, out uint id) && NvidiaValue.TryParse(entry.Value, entry.ValueType, out NvidiaValue? value))
                wanted[id] = (entry.Name, value);
            else
                failures.Add(entry.Name + ": " + Strings.Nvidia_InvalidValue);
        }

        List<AppliedSetting> ledger = LoadLedger();
        List<Change> remaining;
        using (NvidiaDriverSession session = new())
        {
            List<Change> changes = [];
            foreach (string profile in session.FindRobloxProfiles(create: true))
            {
                Dictionary<uint, NvidiaSetting> live = session.Read(profile);
                foreach ((uint id, (string name, NvidiaValue value)) in wanted)
                {
                    NvidiaSetting? current = live.GetValueOrDefault(id);
                    if (current?.Value != value)
                        changes.Add(new Change(profile, id, value) { Name = name, Previous = current is { IsPredefined: false } ? current.Value : null });
                }
                changes.AddRange(Reverts(ledger.Where(item => item.Profile == profile && !wanted.ContainsKey(item.Id)), live));
            }
            remaining = WriteAndRecord(session, changes, ledger);
        }
        return Finish(FinishElevated(remaining, ledger), failures, Strings.Nvidia_Applied);
    }

    private static NvidiaApplyResult Reset()
    {
        const string LOG_IDENT = "NvidiaProfileManager::Reset";
        List<AppliedSetting> ledger = [];
        List<Change> remaining = [];
        using (NvidiaDriverSession session = new())
        {
            try
            {
                foreach (string profile in session.FindRobloxProfiles(create: false))
                    session.Restore(profile);
                session.Save();
            }
            catch (NvidiaDriverException ex)
            {
                App.Logger.WriteWarning(LOG_IDENT, "Restoring the whole profile failed, resetting each setting instead: " + ex.Message);
            }
        }
        using (NvidiaDriverSession session = new())
        {
            foreach (string profile in session.FindRobloxProfiles(create: false))
            {
                remaining.AddRange(
                    session.Read(profile)
                        .Where(setting => !setting.Value.IsPredefined)
                        .Select(setting => new Change(profile, setting.Key, null) { Name = HexId(setting.Key), Reverts = true })
                );
            }
            if (remaining.Count > 0)
                remaining = WriteAndRecord(session, remaining, ledger);
        }
        remaining = FinishElevated(remaining, ledger);
        if (remaining.Count == 0)
            SaveLedger([]);
        return Finish(remaining, [], Strings.Nvidia_ResetDone);
    }

    private static NvidiaApplyResult RestoreForUninstall()
    {
        NvidiaApplyResult nothing = new(true, "There were no NVIDIA settings to restore");
        if (NvApi.Status == NvStatus.LibraryNotFound)
            return nothing;

        bool tracked = File.Exists(LedgerPath);
        List<AppliedSetting> ledger = LoadLedger();
        List<NvidiaEditorEntry> untracked = tracked ? [] : NvidiaNip.LoadDefault();
        if (ledger.Count == 0 && untracked.Count == 0)
            return nothing;

        List<Change> remaining;
        using (NvidiaDriverSession session = new())
        {
            foreach (string profile in session.FindRobloxProfiles(create: false))
            {
                foreach (NvidiaEditorEntry entry in untracked)
                {
                    if (NvidiaNip.TryParseId(entry.SettingId, out uint id) && NvidiaValue.TryParse(entry.Value, entry.ValueType, out NvidiaValue? value))
                        ledger.Add(new AppliedSetting { Profile = profile, Id = id, Value = value });
                }
            }
            List<Change> changes = [.. ledger.GroupBy(item => item.Profile).SelectMany(group => Reverts(group, session.Read(group.Key)))];
            remaining = WriteAndRecord(session, changes, ledger);
        }
        return Finish(FinishElevated(remaining, ledger), [], Strings.Nvidia_ResetDone);
    }

    private static List<Change> Reverts(IEnumerable<AppliedSetting> items, Dictionary<uint, NvidiaSetting> live) =>
        [
            .. items
                .Where(item => live.TryGetValue(item.Id, out NvidiaSetting? current) && !current.IsPredefined && current.Value == item.Value)
                .Select(item => new Change(item.Profile, item.Id, item.Original) { Name = HexId(item.Id), Reverts = true }),
        ];

    private static List<Change> WriteAndRecord(NvidiaDriverSession session, List<Change> changes, List<AppliedSetting> ledger)
    {
        if (changes.Count == 0)
            return [];
        Write(session, changes);
        return Record(session, changes, ledger);
    }

    private static void Write(NvidiaDriverSession session, List<Change> changes)
    {
        foreach (Change change in changes)
            change.Status = session.Write(change.Profile, change.Id, change.Value);
        session.Save();
    }

    private static List<Change> Record(NvidiaDriverSession session, List<Change> changes, List<AppliedSetting> ledger)
    {
        List<Change> remaining = [];
        foreach (IGrouping<string, Change> group in changes.GroupBy(change => change.Profile))
        {
            Dictionary<uint, NvidiaSetting> live = session.Read(group.Key);
            foreach (Change change in group)
            {
                NvidiaSetting? current = live.GetValueOrDefault(change.Id);
                bool applied = change.Value is null ? current is null or { IsPredefined: true } : current?.Value == change.Value;
                if (!applied)
                {
                    remaining.Add(change);
                    continue;
                }

                AppliedSetting? tracked = ledger.Find(item => item.Profile == change.Profile && item.Id == change.Id);
                if (change.Reverts || change.Value is null)
                {
                    if (tracked is not null)
                        ledger.Remove(tracked);
                    continue;
                }
                if (tracked is null)
                    ledger.Add(tracked = new AppliedSetting { Profile = change.Profile, Id = change.Id, Original = change.Previous });
                else if (change.Previous != tracked.Value)
                    tracked.Original = change.Previous;
                tracked.Value = change.Value;
            }
        }
        SaveLedger(ledger);
        return remaining;
    }

    private static List<Change> FinishElevated(List<Change> remaining, List<AppliedSetting> ledger)
    {
        List<Change> denied = remaining.FindAll(change => change.Status == NvStatus.InvalidUserPrivilege);
        if (denied.Count == 0 || ProcessElevation.IsAdministrator() || !RunElevated(denied))
            return remaining;

        using NvidiaDriverSession session = new();
        List<Change> failed = Record(session, denied, ledger);
        foreach (Change change in failed)
            change.Status = NvStatus.SettingNotFound;
        return [.. remaining.Except(denied), .. failed];
    }

    private static bool RunElevated(List<Change> changes)
    {
        const string LOG_IDENT = "NvidiaProfileManager::RunElevated";
        string path = Path.Combine(Path.GetTempPath(), "Voidstrap", Path.GetRandomFileName() + ".json");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(changes));
            ProcessStartInfo start = new(Paths.Process) { UseShellExecute = true, Verb = "runas" };
            start.ArgumentList.Add("-nvapply");
            start.ArgumentList.Add(path);
            using Process? helper = Process.Start(start);
            helper?.WaitForExit();
            return helper is not null;
        }
        catch (Win32Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Administrator access was not granted: " + ex.Message);
            return false;
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static NvidiaApplyResult Finish(List<Change> remaining, List<string> failures, string success)
    {
        failures.AddRange(
            remaining.Select(change =>
                change.Name + ": " + (change.Status == NvStatus.InvalidUserPrivilege ? Strings.Nvidia_NeedsAdmin : Strings.Nvidia_Unsupported)
            )
        );
        failures = [.. failures.Distinct()];
        if (failures.Count == 0)
            return new NvidiaApplyResult(true, success);

        string list = string.Join("\n", failures.Take(MaxFailuresShown));
        if (failures.Count > MaxFailuresShown)
            list += "\n+" + (failures.Count - MaxFailuresShown);
        return new NvidiaApplyResult(false, Strings.Nvidia_Partial + "\n\n" + list);
    }

    private static string HexId(uint id) => "0x" + id.ToString("X8", CultureInfo.InvariantCulture);

    private static List<AppliedSetting> LoadLedger()
    {
        const string LOG_IDENT = "NvidiaProfileManager::LoadLedger";
        if (!File.Exists(LedgerPath))
            return [];
        try
        {
            return JsonSerializer.Deserialize<List<AppliedSetting>>(File.ReadAllText(LedgerPath)) ?? [];
        }
        catch (JsonException ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The list of applied NVIDIA settings is damaged: " + ex.Message);
            return [];
        }
    }

    private static void SaveLedger(List<AppliedSetting> ledger)
    {
        Directory.CreateDirectory(Paths.NipProfiles);
        string temporary = LedgerPath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(ledger));
        File.Move(temporary, LedgerPath, true);
    }
}
