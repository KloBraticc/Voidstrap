using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Voidstrap.Integrations;

internal sealed class AvatarSceneBuilder
{
    private readonly TaskCompletionSource<AvatarScene?> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private readonly Func<long, CancellationToken, Task<byte[]?>> _fetch;

    private readonly Action<string> _log;

    private readonly CancellationToken _token;

    private AvatarBuildHandle _build = new();

    private AvatarSceneBuilder(Func<long, CancellationToken, Task<byte[]?>> fetch, Action<string> log, CancellationToken token)
    {
        _fetch = fetch;
        _log = log;
        _token = token;
    }

    public static async Task<AvatarScene?> BuildAsync(
        AvatarState state,
        string installRoot,
        Func<long, CancellationToken, Task<byte[]?>> fetch,
        Action<string> log,
        CancellationToken token,
        int detail = 0
    )
    {
        if (!NativeImaging.IsAvailable)
            return null;
        AvatarSceneBuilder builder = new(fetch, log, token);
        GCHandle self = GCHandle.Alloc(builder);
        try
        {
            builder.Start(self, Describe(state, detail), Path.Combine(installRoot, "content"));
            using CancellationTokenRegistration stop = token.Register(builder.Stop);
            AvatarScene? scene = await builder._done.Task;
            token.ThrowIfCancellationRequested();
            return scene;
        }
        finally
        {
            self.Free();
            builder._build.Dispose();
        }
    }

    private unsafe void Start(GCHandle self, string outfit, string content)
    {
        NativeAvatar.Host host = new() { Context = GCHandle.ToIntPtr(self), Fetch = &OnFetch, Log = &OnLog, Done = &OnDone };
        _build = NativeAvatar.CreateBuild(host, outfit, content);
        if (_build.IsInvalid)
            _done.TrySetResult(null);
        else
            NativeAvatar.StartBuild(_build);
    }

    private void Stop() => NativeAvatar.StopBuild(_build);

    private async Task SupplyAsync(long id)
    {
        byte[]? bytes = null;
        try
        {
            bytes = await _fetch(id, _token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _log("Asset " + id.ToString(CultureInfo.InvariantCulture) + " could not be loaded: " + ex.Message);
        }
        NativeAvatar.Supply(_build, id, bytes);
    }

    private static AvatarSceneBuilder Find(nint context) => (AvatarSceneBuilder)GCHandle.FromIntPtr(context).Target!;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnFetch(nint context, long id)
    {
        AvatarSceneBuilder builder = Find(context);
        _ = Task.Run(() => builder.SupplyAsync(id), CancellationToken.None);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe void OnLog(nint context, byte* text, nuint length) => Find(context)._log(NativeAvatar.ReadText(text, length));

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnDone(nint context, nint scene) => Find(context)._done.TrySetResult(AvatarScene.From(scene));

    private static string Describe(AvatarState state, int detail)
    {
        StringBuilder lines = new();
        if (detail > 0)
            lines.Append(CultureInfo.InvariantCulture, $"detail\t{detail}\n");
        if (state.AvatarType == "R6")
            lines.Append("classic\n");
        foreach ((string name, double value) in state.Scales)
            lines.Append(CultureInfo.InvariantCulture, $"scale\t{name}\t{value}\n");
        foreach ((string name, string value) in state.BodyColors)
            lines.Append(CultureInfo.InvariantCulture, $"color\t{name}\t{value}\n");
        foreach (AvatarAsset asset in state.Assets)
        {
            lines.Append(CultureInfo.InvariantCulture, $"item\t{asset.Id}\t{asset.TypeName}");
            DescribePlacement(lines, asset.MetaJson);
            lines.Append('\n');
        }
        return lines.ToString();
    }

    private static void DescribePlacement(StringBuilder lines, string? metaJson)
    {
        int order = 0;
        double[] numbers = [];
        try
        {
            using JsonDocument meta = JsonDocument.Parse(string.IsNullOrEmpty(metaJson) ? "{}" : metaJson);
            if (meta.RootElement.ValueKind == JsonValueKind.Object)
            {
                if (meta.RootElement.TryGetProperty("order", out JsonElement value) && value.ValueKind == JsonValueKind.Number)
                    value.TryGetInt32(out order);
                numbers = [.. ReadTriple(meta.RootElement, "position", 0), .. ReadTriple(meta.RootElement, "rotation", 0), .. ReadTriple(meta.RootElement, "scale", 1)];
            }
        }
        catch (JsonException) { }
        lines.Append(CultureInfo.InvariantCulture, $"\t{order}");
        foreach (double number in numbers)
            lines.Append(CultureInfo.InvariantCulture, $"\t{number}");
    }

    private static double[] ReadTriple(JsonElement root, string name, double fallback)
    {
        if (!root.TryGetProperty(name, out JsonElement group) || group.ValueKind != JsonValueKind.Object)
            return [fallback, fallback, fallback];
        double Read(string axis) =>
            group.TryGetProperty(axis, out JsonElement value) && value.ValueKind == JsonValueKind.Number && double.IsFinite(value.GetDouble()) ? value.GetDouble() : fallback;
        double[] triple = [Read("X"), Read("Y"), Read("Z")];
        return name == "scale" && Array.Exists(triple, static value => value <= 0) ? [1, 1, 1] : triple;
    }
}
