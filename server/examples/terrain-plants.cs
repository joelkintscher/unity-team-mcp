// Scatter trees and grass on a terrain, depending on slope and height
var tree = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Examples/Tree.prefab");
var grass = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Examples/Grass.prefab");
var terrain = Terrain.activeTerrain;
var data = terrain.terrainData;
Undo.RegisterCompleteObjectUndo(data, "Scatter plants");
Random.InitState(7); // The same result every time.

data.treePrototypes = new[] { new TreePrototype { prefab = tree } };
data.RefreshPrototypes();
var trees = new List<TreeInstance>();
for (var i = 0; i < 400; i++)
{
    float x = Random.value, z = Random.value; // 0 to 1 across the terrain
    if (data.GetSteepness(x, z) > 25) continue;
    var scale = Random.Range(0.8f, 1.2f);
    trees.Add(new TreeInstance
    {
        prototypeIndex = 0, position = new Vector3(x, 0, z), rotation = Random.Range(0, Mathf.PI * 2),
        widthScale = scale, heightScale = scale, color = Color.white, lightmapColor = Color.white,
    });
}
data.SetTreeInstances(trees.ToArray(), snapToHeightmap: true);

data.SetDetailResolution(256, 32);
data.SetDetailScatterMode(DetailScatterMode.InstanceCountMode); // The map holds the plants per cell.
var detail = new DetailPrototype
{
    prototype = grass, usePrototypeMesh = true, renderMode = DetailRenderMode.VertexLit, useInstancing = true,
    minWidth = 0.8f, maxWidth = 1.2f, minHeight = 0.8f, maxHeight = 1.2f,
};
if (!detail.Validate(out var problem)) throw new Exception(problem); // E.g. a material without GPU instancing
data.detailPrototypes = new[] { detail };
var map = new int[data.detailHeight, data.detailWidth]; // [z, x]
for (var z = 0; z < data.detailHeight; z++)
    for (var x = 0; x < data.detailWidth; x++)
        map[z, x] = data.GetSteepness((float)x / data.detailWidth, (float)z / data.detailHeight) < 20 ? 3 : 0;
data.SetDetailLayer(0, 0, 0, map);
terrain.Flush();
EditorUtility.SetDirty(data);
AssetDatabase.SaveAssets();
return new { trees = data.treeInstanceCount, grass = map.Cast<int>().Sum() };
