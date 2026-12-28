namespace Voidstrap.Integrations.Keystrokes;

internal readonly record struct KeystrokeSnapshot(int Kps, int MaxKps, int Total, int Bpm);

internal sealed class KeystrokeTelemetry
{
    public const int RateWindowMs = 1000;

    public const int BpmWindowMs = 2000;

    private const int BpmIntervalCount = 16;

    private const double ChordWindowMs = 20;

    private const int MaxSamplesPerScope = 4096;

    private readonly Dictionary<string, Queue<double>> _byInput = new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, Scope> _scopes = new(StringComparer.Ordinal);

    private sealed class Scope(HashSet<string> inputs)
    {
        public HashSet<string> Inputs { get; } = inputs;

        public Queue<double> Presses { get; } = new();

        public int Total { get; set; }

        public int MaxKps { get; set; }
    }

    public void Configure(IEnumerable<string> trackedInputs, IEnumerable<IReadOnlyCollection<string>> explicitScopes)
    {
        HashSet<string> neededInputs = new(StringComparer.OrdinalIgnoreCase);
        foreach (string input in trackedInputs)
            AddName(neededInputs, input);
        foreach (IReadOnlyCollection<string> scope in explicitScopes)
        {
            foreach (string input in scope)
                AddName(neededInputs, input);
        }

        foreach (string removed in _byInput.Keys.Where(input => !neededInputs.Contains(input)).ToArray())
            _byInput.Remove(removed);
        foreach (string input in neededInputs)
            _byInput.TryAdd(input, new Queue<double>());

        Dictionary<string, Scope> nextScopes = new(StringComparer.Ordinal);
        RegisterScope(nextScopes, trackedInputs);
        foreach (IReadOnlyCollection<string> scope in explicitScopes)
            RegisterScope(nextScopes, scope);

        _scopes.Clear();
        foreach ((string key, Scope scope) in nextScopes)
            _scopes.Add(key, scope);
    }

    public void RecordPress(string input, double now)
    {
        if (!_byInput.TryGetValue(input, out Queue<double>? inputPresses))
            return;

        Enqueue(inputPresses, now);
        Trim(inputPresses, now - RateWindowMs);
        foreach (Scope scope in _scopes.Values)
        {
            if (!scope.Inputs.Contains(input))
                continue;
            Enqueue(scope.Presses, now);
            Trim(scope.Presses, now - BpmWindowMs);
            scope.Total++;
            int kps = CountSince(scope.Presses, now - RateWindowMs);
            if (kps > scope.MaxKps)
                scope.MaxKps = kps;
        }
    }

    public void Advance(double now)
    {
        foreach (Queue<double> inputPresses in _byInput.Values)
            Trim(inputPresses, now - RateWindowMs);
        foreach (Scope scope in _scopes.Values)
            Trim(scope.Presses, now - BpmWindowMs);
    }

    public KeystrokeSnapshot GetSnapshot(IEnumerable<string> inputs, double now)
    {
        if (!_scopes.TryGetValue(ScopeKey(inputs), out Scope? scope))
            return default;
        return new KeystrokeSnapshot(
            CountSince(scope.Presses, now - RateWindowMs),
            scope.MaxKps,
            scope.Total,
            ComputeBpm(scope.Presses, now)
        );
    }

    public int GetInputCount(string input, double now) =>
        _byInput.TryGetValue(input, out Queue<double>? inputPresses)
            ? CountSince(inputPresses, now - RateWindowMs)
            : 0;

    public bool HasRecentActivity(double now) =>
        _byInput.Values.Any(queue => CountSince(queue, now - RateWindowMs) > 0)
        || _scopes.Values.Any(scope => CountSince(scope.Presses, now - BpmWindowMs) > 0);

    public void Reset()
    {
        foreach (Queue<double> inputPresses in _byInput.Values)
            inputPresses.Clear();
        foreach (Scope scope in _scopes.Values)
        {
            scope.Presses.Clear();
            scope.Total = 0;
            scope.MaxKps = 0;
        }
    }

    private void RegisterScope(Dictionary<string, Scope> nextScopes, IEnumerable<string> inputs)
    {
        string[] names = Normalize(inputs);
        string key = ScopeKey(names);
        if (nextScopes.ContainsKey(key))
            return;
        if (_scopes.TryGetValue(key, out Scope? existing))
        {
            nextScopes.Add(key, existing);
            return;
        }
        nextScopes.Add(key, new Scope(new HashSet<string>(names, StringComparer.OrdinalIgnoreCase)));
    }

    private static string ScopeKey(IEnumerable<string> inputs) =>
        string.Join('\u001F', Normalize(inputs)).ToUpperInvariant();

    private static string[] Normalize(IEnumerable<string> inputs) =>
        inputs
            .Select(static input => input.Trim())
            .Where(static input => input.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private static void AddName(HashSet<string> inputs, string input)
    {
        string name = input.Trim();
        if (name.Length > 0)
            inputs.Add(name);
    }

    private static void Enqueue(Queue<double> queue, double timestamp)
    {
        queue.Enqueue(timestamp);
        while (queue.Count > MaxSamplesPerScope)
            queue.Dequeue();
    }

    private static void Trim(Queue<double> queue, double cutoff)
    {
        while (queue.TryPeek(out double timestamp) && timestamp < cutoff)
            queue.Dequeue();
    }

    private static int CountSince(Queue<double> queue, double cutoff)
    {
        int count = 0;
        foreach (double timestamp in queue)
        {
            if (timestamp >= cutoff)
                count++;
        }
        return count;
    }

    private static int ComputeBpm(Queue<double> presses, double now)
    {
        if (presses.Count < 2 || now - presses.Last() >= BpmWindowMs)
            return 0;

        double[] times = presses.ToArray();
        List<double> taps = new(times.Length);
        double groupStart = times[0];
        for (int index = 1; index < times.Length; index++)
        {
            double timestamp = times[index];
            if (timestamp - groupStart < ChordWindowMs)
                continue;
            taps.Add(groupStart);
            groupStart = timestamp;
        }
        taps.Add(groupStart);
        if (taps.Count < 2)
            return 0;

        List<double> intervals = new(BpmIntervalCount);
        for (int index = taps.Count - 1; index > 0 && intervals.Count < BpmIntervalCount; index--)
        {
            double interval = taps[index] - taps[index - 1];
            if (interval > 0 && interval <= BpmWindowMs)
                intervals.Add(interval);
        }
        if (intervals.Count == 0)
            return 0;

        intervals.Sort();
        int middle = intervals.Count / 2;
        double median = intervals.Count % 2 == 1
            ? intervals[middle]
            : (intervals[middle - 1] + intervals[middle]) / 2;
        return median <= 0 ? 0 : (int)Math.Round(60000 / median, MidpointRounding.AwayFromZero);
    }
}
