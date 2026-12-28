// Create a terrain from noise and paint its layers by slope
using UnityEngine.Rendering;
var folder = "Assets/Examples";
Directory.CreateDirectory(folder);

var data = new TerrainData { heightmapResolution = 257, alphamapResolution = 256 };
data.size = new Vector3(200, 40, 200); // Only now, because the resolution changes the size.
var n = data.heightmapResolution;
var heights = new float[n, n]; // [z, x], from 0 to 1 of size.y
for (var z = 0; z < n; z++)
    for (var x = 0; x < n; x++)
        heights[z, x] = 0.7f * Mathf.PerlinNoise(x * 0.015f, z * 0.015f) + 0.1f * Mathf.PerlinNoise(x * 0.06f, z * 0.06f);
data.SetHeights(0, 0, heights);
AssetDatabase.CreateAsset(data, folder + "/Terrain.asset");

TerrainLayer Layer(string name, Color color)
{
    // Plain colors here; normally diffuseTexture and normalMapTexture come from the project. An alpha channel in the
    // diffuse texture counts as smoothness: opaque means shiny like a mirror.
    var texture = new Texture2D(4, 4, TextureFormat.RGB24, true) { name = name };
    texture.SetPixels(Enumerable.Repeat(color, 16).ToArray());
    texture.Apply();
    AssetDatabase.AddObjectToAsset(texture, data);
    var layer = new TerrainLayer { diffuseTexture = texture, tileSize = new Vector2(5, 5), smoothness = 0 };
    AssetDatabase.CreateAsset(layer, $"{folder}/{name}.terrainlayer");
    return layer;
}
data.terrainLayers = new[] { Layer("Grass", new Color(0.3f, 0.42f, 0.18f)), Layer("Rock", new Color(0.4f, 0.38f, 0.36f)) };

var m = data.alphamapResolution;
var weights = new float[m, m, 2]; // [z, x, layer]; the weights of a point add up to 1.
for (var z = 0; z < m; z++)
    for (var x = 0; x < m; x++)
    {
        var rock = Mathf.InverseLerp(15, 30, data.GetSteepness(x / (m - 1f), z / (m - 1f)));
        weights[z, x, 0] = 1 - rock;
        weights[z, x, 1] = rock;
    }
data.SetAlphamaps(0, 0, weights);

var terrain = Terrain.CreateTerrainGameObject(data).GetComponent<Terrain>();
if (GraphicsSettings.currentRenderPipeline != null)
    terrain.materialTemplate = GraphicsSettings.currentRenderPipeline.defaultTerrainMaterial;
Undo.RegisterCreatedObjectUndo(terrain.gameObject, "Create terrain");
AssetDatabase.SaveAssets();
return new { terrain.name, center = terrain.SampleHeight(new Vector3(100, 0, 100)), layers = data.terrainLayers.Length };
