using System;
using System.IO;
using System.Reflection;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// KSA's window glass shaders (MeshGlassIndirect / ...Raytraced) hard-code 75 % opacity and a 90 % dark tint for every
/// glass. The HLS windows (tools/hls/iva.py) want their own (user 10-30: realistic, the sun reflecting): a copy of each
/// shader where a glass material whose ORM ambient-occlusion channel is below 0.99 takes its opacity from it and its tint
/// from its diffuse colour. Every other glass (AO 1) draws exactly as before. The copies include KSA's own files by
/// absolute path, so they follow KSA's lighting code; written once at startup, then the renderer rebuilds its pipelines.
/// </summary>
internal static class GlassShader
{
    private static bool _done;

    public static void Apply()
    {
        if (_done) return;
        _done = true;
        try
        {
            int n = 0;
            foreach (string id in new[] { "MeshGlassIndirectFrag", "MeshGlassIndirectRaytracedFrag" })
                if (Swap(id)) n++;
            if (n > 0) Program.RendererRebuildNeeded = true;
            Log.Info($"glass shader: {n} KSA glass shader(s) with per-material opacity");
        }
        catch (Exception ex)
        {
            Log.Warn($"glass shader: {ex.Message}");
        }
    }

    private static bool Swap(string id)
    {
        ShaderReference? sr = ModLibrary.Get<ShaderReference>(id);
        if (sr == null) { Log.Warn($"glass shader: no '{id}'"); return false; }
        string src = sr.ModPath;
        if (!File.Exists(src)) { Log.Warn($"glass shader: '{src}' missing"); return false; }
        string dir = Path.GetDirectoryName(Path.GetFullPath(src))!;
        string text = File.ReadAllText(src);
        const string op = "float glassOpacity = 0.75;";
        const string tint = "vec3 glassColor = mix(albedo.xyz, vec3(0.1, 0.1, 0.1), 0.9);";
        if (!text.Contains(op) || !text.Contains(tint)) { Log.Warn($"glass shader: '{id}' changed in this KSA version, left as it is"); return false; }
        text = text.Replace(op, "float glassOpacity = ao < 0.99 ? ao : 0.75;   // KittenJeb: per-material opacity (AO < 0.99)")
                   .Replace(tint, "vec3 glassColor = ao < 0.99 ? albedo.xyz : mix(albedo.xyz, vec3(0.1, 0.1, 0.1), 0.9);");
        // the relative includes, absolute: the copy lives in KittenJeb's folder
        text = System.Text.RegularExpressions.Regex.Replace(text, "#include \"([^\"]+)\"",
            m => "#include \"" + Path.GetFullPath(Path.Combine(dir, m.Groups[1].Value)).Replace('\\', '/') + "\"");
        string outDir = Path.Combine(Path.GetDirectoryName(typeof(GlassShader).Assembly.Location) ?? ".", "Shaders");
        Directory.CreateDirectory(outDir);
        string dst = Path.Combine(outDir, Path.GetFileName(src));
        File.WriteAllText(dst, text);
        sr.LocalPath = dst;
        // recompile now (KSA compiled the original at load; the glass pipelines take Shader.Value as it is)
        MethodInfo? compile = typeof(ShaderReference).GetMethod("Compile", BindingFlags.Instance | BindingFlags.NonPublic);
        object? mod = compile?.Invoke(sr, null);
        if (mod == null) { Log.Warn($"glass shader: '{id}' did not compile"); return false; }
        typeof(ShaderReference).GetProperty("Shader")!.GetSetMethod(true)!.Invoke(sr, new[] { mod });
        return true;
    }
}
