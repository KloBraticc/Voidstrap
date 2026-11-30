using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Text;

namespace Voidstrap.UI;

public static class LinuxVectorQuality
{
    private const string LogIdent = "LinuxVectorQuality";
    private const string CommentPrefix = "/" + "/";

    private const string TextGammaAnchor = """
    output.color = select(
        input.color,
        textStyle.color,
        hasSharedTextStyle);
    output.texCoord = mix(texCoordMin, texCoordMax, local_uv);
    output.cornerRadius = select(1.43, -1.43, aliasedText);
    output.strokeThickness = 1.15;
""";

    private const string TextGammaReplacement = """
    let resolvedColor = select(
        input.color,
        textStyle.color,
        hasSharedTextStyle);
    let fgLuma = clamp(dot(resolvedColor.rgb, vec3<f32>(0.2126, 0.7152, 0.0722)), 0.0, 1.0);
    let textGamma = mix(1.22, 0.72, fgLuma);
    output.color = resolvedColor;
    output.texCoord = mix(texCoordMin, texCoordMax, local_uv);
    output.cornerRadius = select(textGamma, -textGamma, aliasedText);
    output.strokeThickness = mix(1.08, 1.0, fgLuma);
""";

    private const string VectorMainSignatureAnchor = "fn vector_fs_main(input: VertexOutput, maskAlpha: f32) -> vec4<f32> {";

    private const string VectorMainSignatureReplacement = "fn vector_fs_main(input: VertexOutput, maskAlpha: f32, applyCoverageGamma: bool) -> vec4<f32> {";

    private const string VectorStrokePowAnchor = "        let antialiasedAlpha = pow(linearAntialiasedAlpha, 0.7);";

    private const string VectorStrokePowReplacement = "        let antialiasedAlpha = linearAntialiasedAlpha;";

    private const string VectorReturnAnchor = "    return vec4<f32>(finalColor.rgb, finalColor.a * shapeAlpha * maskAlpha);";

    private const string VectorReturnReplacement = """
    if (applyCoverageGamma && !aliasedEdge && shapeAlpha > 0.0 && shapeAlpha < 1.0 && ((sType == 1u && input.strokeThickness > 0.0) || sType == 3u || sType == 5u || sType == 6u || sType == 12u || sType == 13u || (sType >= 14u && sType <= 17u) || sType == 22u || sType == 23u || (sType == 4u && input.cornerRadius <= 0.0))) {
        let fgLuma = clamp(dot(finalColor.rgb, vec3<f32>(0.2126, 0.7152, 0.0722)), 0.0, 1.0);
        shapeAlpha = pow(shapeAlpha, mix(1.06, 0.72, fgLuma));
    }
    return vec4<f32>(finalColor.rgb, finalColor.a * shapeAlpha * maskAlpha);
""";

    private const string VectorEntryPointsAnchor = """
@fragment
fn fs_main(input: VertexOutput) -> @location(0) vec4<f32> {
    let maskAlpha = sample_mask_alpha(input.position.xy);
    let color = vector_fs_main(input, maskAlpha);
    if (maskAlpha <= 0.0) {
        discard;
    }
    return color;
}

@fragment
fn fs_main_unmasked(input: VertexOutput) -> @location(0) vec4<f32> {
    return vector_fs_main(input, 1.0);
}

@fragment
fn fs_main_premultiplied(input: VertexOutput) -> @location(0) vec4<f32> {
    let maskAlpha = sample_mask_alpha(input.position.xy);
    let color = vector_fs_main(input, maskAlpha);
    if (maskAlpha <= 0.0) {
        discard;
    }
    return vec4<f32>(color.rgb * color.a, color.a);
}

@fragment
fn fs_main_premultiplied_unmasked(input: VertexOutput) -> @location(0) vec4<f32> {
    let color = vector_fs_main(input, 1.0);
    return vec4<f32>(color.rgb * color.a, color.a);
}

@fragment
fn fs_mask(input: VertexOutput) -> @location(0) vec4<f32> {
    let maskAlpha = sample_mask_alpha(input.position.xy);
    let color = vector_fs_main(input, maskAlpha);
    if (maskAlpha <= 0.0) {
        discard;
    }
    return vec4<f32>(color.a, 0.0, 0.0, 1.0);
}

@fragment
fn fs_mask_unmasked(input: VertexOutput) -> @location(0) vec4<f32> {
    let color = vector_fs_main(input, 1.0);
    return vec4<f32>(color.a, 0.0, 0.0, 1.0);
}
""";

    private const string VectorEntryPointsReplacement = """
@fragment
fn fs_main(input: VertexOutput) -> @location(0) vec4<f32> {
    let maskAlpha = sample_mask_alpha(input.position.xy);
    let color = vector_fs_main(input, maskAlpha, true);
    if (maskAlpha <= 0.0) {
        discard;
    }
    return color;
}

@fragment
fn fs_main_unmasked(input: VertexOutput) -> @location(0) vec4<f32> {
    return vector_fs_main(input, 1.0, true);
}

@fragment
fn fs_main_premultiplied(input: VertexOutput) -> @location(0) vec4<f32> {
    let maskAlpha = sample_mask_alpha(input.position.xy);
    let color = vector_fs_main(input, maskAlpha, true);
    if (maskAlpha <= 0.0) {
        discard;
    }
    return vec4<f32>(color.rgb * color.a, color.a);
}

@fragment
fn fs_main_premultiplied_unmasked(input: VertexOutput) -> @location(0) vec4<f32> {
    let color = vector_fs_main(input, 1.0, true);
    return vec4<f32>(color.rgb * color.a, color.a);
}

@fragment
fn fs_mask(input: VertexOutput) -> @location(0) vec4<f32> {
    let maskAlpha = sample_mask_alpha(input.position.xy);
    let color = vector_fs_main(input, maskAlpha, false);
    if (maskAlpha <= 0.0) {
        discard;
    }
    return vec4<f32>(color.a, 0.0, 0.0, 1.0);
}

@fragment
fn fs_mask_unmasked(input: VertexOutput) -> @location(0) vec4<f32> {
    let color = vector_fs_main(input, 1.0, false);
    return vec4<f32>(color.a, 0.0, 0.0, 1.0);
}
""";

    private const string PathSampleGridAnchor = "    let sampleGrid = clamp(uniforms.sampleGrid, 1u, 8u);";

    private const string PathSampleGridReplacement = "    let sampleGrid = select(clamp(uniforms.sampleGrid, 1u, 8u), 8u, uniforms.width <= 128u && uniforms.height <= 128u);";

    private static bool _installed;

    public static void Install()
    {
        if (_installed || !Voidstrap.Utility.Platform.UsesLinuxHost)
            return;

        _installed = true;
        if (Environment.GetEnvironmentVariable("VOIDSTRAP_VECTOR_QUALITY") == "0")
        {
            App.Logger.WriteLine(LogIdent, "Vector quality tuning is turned off by VOIDSTRAP_VECTOR_QUALITY");
            return;
        }
        if (Voidstrap.Utility.LinuxStartup.SafeMode)
        {
            App.Logger.WriteLine(LogIdent, "Safe mode is on, keeping default vector shaders");
            return;
        }

        Type? shaders = Type.GetType("ProGPU.Backend.Shaders, ProGPU.Backend", false);
        if (shaders is null)
        {
            App.Logger.WriteLine(LogIdent, "The renderer shader container was not found, keeping default vector shaders");
            return;
        }

        RuntimeHelpers.RunClassConstructor(shaders.TypeHandle);

        List<string> applied = [];
        if (PatchShaderField(shaders, "TextShader", PatchTextShader))
            applied.Add("text");
        if (PatchShaderField(shaders, "VectorShader", PatchVectorShader))
            applied.Add("vector");
        if (PatchShaderField(shaders, "PathRasterizerShader", PatchPathRasterizerShader))
            applied.Add("path");

        if (applied.Count == 3)
            App.Logger.WriteLine(LogIdent, "Applied luminance aware coverage for text, vector, and path shaders");
        else if (applied.Count > 0)
            App.Logger.WriteLine(LogIdent, "Partially applied vector quality tuning for " + string.Join(", ", applied));
        else
            App.Logger.WriteLine(LogIdent, "The renderer shaders changed, keeping default vector shaders");
    }

    private static string? PatchTextShader(string normalized)
    {
        string anchor = Normalize(TextGammaAnchor);
        if (CountOccurrences(normalized, anchor) != 1)
            return null;
        return normalized.Replace(anchor, Normalize(TextGammaReplacement), StringComparison.Ordinal);
    }

    private static string? PatchVectorShader(string normalized)
    {
        string sigAnchor = VectorMainSignatureAnchor;
        string powAnchor = VectorStrokePowAnchor;
        string retAnchor = VectorReturnAnchor;
        string entryAnchor = Normalize(VectorEntryPointsAnchor);
        if (
            CountOccurrences(normalized, sigAnchor) != 1
            || CountOccurrences(normalized, powAnchor) != 1
            || CountOccurrences(normalized, retAnchor) != 1
            || CountOccurrences(normalized, entryAnchor) != 1
        )
        {
            return null;
        }

        return normalized
            .Replace(sigAnchor, VectorMainSignatureReplacement, StringComparison.Ordinal)
            .Replace(powAnchor, VectorStrokePowReplacement, StringComparison.Ordinal)
            .Replace(retAnchor, Normalize(VectorReturnReplacement).TrimEnd('\n'), StringComparison.Ordinal)
            .Replace(entryAnchor, Normalize(VectorEntryPointsReplacement), StringComparison.Ordinal);
    }

    private static string? PatchPathRasterizerShader(string normalized)
    {
        if (CountOccurrences(normalized, PathSampleGridAnchor) != 1)
            return null;
        return normalized.Replace(PathSampleGridAnchor, PathSampleGridReplacement, StringComparison.Ordinal);
    }

    private static bool PatchShaderField(Type shaders, string fieldName, Func<string, string?> transform)
    {
        FieldInfo? field = shaders.GetField(fieldName, BindingFlags.Public | BindingFlags.Static);
        if (field is null || field.FieldType != typeof(string))
            return false;
        if (field.GetValue(null) is not string source)
            return false;

        string normalized = StripComments(Normalize(source));
        string? patched = transform(normalized);
        if (string.IsNullOrEmpty(patched))
            return false;

        DynamicMethod setter = new("Set" + fieldName + "Source", null, [typeof(string)], shaders.Module, true);
        ILGenerator il = setter.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Stsfld, field);
        il.Emit(OpCodes.Ret);
        setter.CreateDelegate<Action<string>>()(patched);

        return ReferenceEquals(field.GetValue(null), patched);
    }

    private static string Normalize(string value)
    {
        return value.Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    private static int CountOccurrences(string source, string value)
    {
        int count = 0;
        int index = source.IndexOf(value, StringComparison.Ordinal);
        while (index >= 0)
        {
            count++;
            index = source.IndexOf(value, index + value.Length, StringComparison.Ordinal);
        }
        return count;
    }

    private static string StripComments(string source)
    {
        StringBuilder builder = new(source.Length);
        foreach (string line in source.Split('\n'))
        {
            int commentIndex = line.IndexOf(CommentPrefix, StringComparison.Ordinal);
            string stripped = (commentIndex >= 0 ? line[..commentIndex] : line).TrimEnd();
            if (stripped.Length == 0 && line.TrimStart().StartsWith(CommentPrefix, StringComparison.Ordinal))
                continue;
            builder.Append(stripped).Append('\n');
        }
        return builder.ToString();
    }
}
