// Find what makes the open scenes heavy: meshes, textures and materials
using UnityEngine.Profiling;
long Triangles(Mesh mesh) => Enumerable.Range(0, mesh.subMeshCount).Sum(i => (long)mesh.GetIndexCount(i) / 3);
var renderers = Object.FindObjectsByType<Renderer>();
var meshes = renderers.Select(r => r is SkinnedMeshRenderer s ? s.sharedMesh : r.TryGetComponent<MeshFilter>(out var f) ? f.sharedMesh : null)
    .Where(m => m != null).GroupBy(m => m)
    .Select(g => new { mesh = g.Key.name, asset = AssetDatabase.GetAssetPath(g.Key), copies = g.Count(), triangles = Triangles(g.Key) * g.Count() });
var used = renderers.SelectMany(r => r.sharedMaterials).Where(m => m != null).Distinct().ToArray();
var textures = used.SelectMany(m => m.GetTexturePropertyNames().Select(m.GetTexture)).Where(t => t != null).Distinct()
    .Select(t => new { texture = t.name, size = $"{t.width}x{t.height}", mb = Math.Round(Profiler.GetRuntimeMemorySizeLong(t) / 1048576.0, 1) });
return new
{
    renderers = renderers.Length, materials = used.Length,
    shadowLights = Object.FindObjectsByType<Light>().Count(l => l.shadows != LightShadows.None),
    meshes = meshes.OrderByDescending(m => m.triangles).Take(10), textures = textures.OrderByDescending(t => t.mb).Take(10),
};
