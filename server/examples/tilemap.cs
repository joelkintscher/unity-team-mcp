// Create a tilemap with a tile asset and paint a level
using UnityEngine.Tilemaps;
var folder = "Assets/Examples";
Directory.CreateDirectory(folder);
var file = folder + "/Ground.png";
var texture = new Texture2D(16, 16);
texture.SetPixels(Enumerable.Repeat(new Color(0.5f, 0.35f, 0.2f), 256).ToArray());
File.WriteAllBytes(file, texture.EncodeToPNG());
AssetDatabase.ImportAsset(file);
var importer = (TextureImporter)AssetImporter.GetAtPath(file);
importer.textureType = TextureImporterType.Sprite;
importer.spriteImportMode = SpriteImportMode.Single;
importer.spritePixelsPerUnit = 16;
importer.filterMode = FilterMode.Point;
importer.SaveAndReimport();

var tile = ScriptableObject.CreateInstance<Tile>();
tile.sprite = AssetDatabase.LoadAssetAtPath<Sprite>(file);
AssetDatabase.CreateAsset(tile, folder + "/Ground.asset");

var grid = new GameObject("Grid", typeof(Grid));
Undo.RegisterCreatedObjectUndo(grid, "Create tilemap");
var map = new GameObject("Level", typeof(Tilemap), typeof(TilemapRenderer), typeof(TilemapCollider2D)).GetComponent<Tilemap>();
map.transform.SetParent(grid.transform, false);
var level = new[]
{
    "#........#",
    "#..##....#",
    "##########",
};
for (var y = 0; y < level.Length; y++)
    for (var x = 0; x < level[y].Length; x++)
        if (level[y][x] == '#') map.SetTile(new Vector3Int(x, level.Length - 1 - y, 0), tile);
map.CompressBounds();
EditorSceneManager.MarkSceneDirty(grid.scene);
return new { tiles = map.GetTilesBlock(map.cellBounds).Count(t => t != null), size = map.size.ToString() };
