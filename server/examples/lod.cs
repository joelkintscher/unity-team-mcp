// Set up levels of detail from the renderers of an object
var model = new GameObject("Rock");
Undo.RegisterCreatedObjectUndo(model, "LOD");
Renderer Level(string name, PrimitiveType type) // Normally the _LOD0, _LOD1, ... children of a model
{
    var o = GameObject.CreatePrimitive(type);
    o.name = name;
    Object.DestroyImmediate(o.GetComponent<Collider>());
    o.transform.SetParent(model.transform, false);
    return o.GetComponent<Renderer>();
}
var group = model.AddComponent<LODGroup>();
group.fadeMode = LODFadeMode.CrossFade;
group.animateCrossFading = true;
group.SetLODs(new[]
{
    // The height on the screen, from 0 to 1, down to which a level is shown
    new LOD(0.4f, new[] { Level("Rock_LOD0", PrimitiveType.Sphere) }),
    new LOD(0.1f, new[] { Level("Rock_LOD1", PrimitiveType.Capsule) }),
    new LOD(0.02f, new[] { Level("Rock_LOD2", PrimitiveType.Cube) }),
});
group.RecalculateBounds();
EditorSceneManager.MarkSceneDirty(model.scene);
return new { group.lodCount, group.size };
