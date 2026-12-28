// Place copies of a prefab on the ground, with a minimum distance
var prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Examples/Tree.prefab");
var center = new Vector3(100, 0, 100);
float radius = 40, distance = 6;
var parent = new GameObject("Placed");
Undo.RegisterCreatedObjectUndo(parent, "Place objects");
Physics.SyncTransforms(); // Otherwise the rays miss what was moved just now.
Random.InitState(3);

var points = new List<Vector3>();
for (var i = 0; i < 300 && points.Count < 25; i++)
{
    var offset = Random.insideUnitCircle * radius;
    var from = center + new Vector3(offset.x, 500, offset.y);
    if (!Physics.Raycast(from, Vector3.down, out var hit, 1000)) continue;
    if (Vector3.Angle(hit.normal, Vector3.up) > 30 || points.Any(p => Vector3.Distance(p, hit.point) < distance)) continue;
    points.Add(hit.point);
    var copy = (GameObject)PrefabUtility.InstantiatePrefab(prefab, parent.transform); // Stays linked to the prefab.
    copy.transform.SetPositionAndRotation(hit.point, Quaternion.Euler(0, Random.Range(0, 360), 0));
}
EditorSceneManager.MarkSceneDirty(parent.scene);
return new { placed = points.Count };
