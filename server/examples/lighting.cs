// Set up sun, ambient light, fog and probes, and bake the lighting
var sun = Object.FindObjectsByType<Light>().FirstOrDefault(l => l.type == LightType.Directional);
if (sun == null)
{
    sun = new GameObject("Sun").AddComponent<Light>();
    sun.type = LightType.Directional;
    Undo.RegisterCreatedObjectUndo(sun.gameObject, "Lighting");
}
Undo.RecordObjects(new Object[] { sun, sun.transform }, "Lighting");
sun.transform.rotation = Quaternion.Euler(35, -40, 0);
sun.color = Mathf.CorrelatedColorTemperatureToRGB(5200);
sun.intensity = 1.6f;
sun.shadows = LightShadows.Soft;
sun.lightmapBakeType = LightmapBakeType.Mixed;

// These belong to the active scene.
RenderSettings.sun = sun;
RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Trilight;
RenderSettings.ambientSkyColor = new Color(0.5f, 0.6f, 0.75f);
RenderSettings.ambientEquatorColor = new Color(0.4f, 0.42f, 0.42f);
RenderSettings.ambientGroundColor = new Color(0.2f, 0.18f, 0.15f);
RenderSettings.fog = true;
RenderSettings.fogMode = FogMode.ExponentialSquared;
RenderSettings.fogDensity = 0.006f;

var probe = new GameObject("Reflection Probe").AddComponent<ReflectionProbe>();
probe.size = new Vector3(20, 8, 20);
Undo.RegisterCreatedObjectUndo(probe.gameObject, "Lighting");
var probes = new GameObject("Light Probes").AddComponent<LightProbeGroup>();
probes.probePositions = (from x in new[] { -5f, 0, 5 } from y in new[] { 0.5f, 3 } from z in new[] { -5f, 0, 5 } select new Vector3(x, y, z)).ToArray();
Undo.RegisterCreatedObjectUndo(probes.gameObject, "Lighting");
EditorSceneManager.MarkSceneDirty(sun.gameObject.scene);

// Baking takes a while and stores its result next to the scene, which must be saved for that. Set bake to true to do it.
var bake = false;
if (bake)
{
    EditorSceneManager.SaveScene(sun.gameObject.scene);
    Lightmapping.lightingSettings = new LightingSettings { lightmapper = LightingSettings.Lightmapper.ProgressiveGPU, lightmapResolution = 10 };
    if (!Lightmapping.BakeAsync()) throw new Exception("Baking did not start.");
    while (Lightmapping.isRunning) await System.Threading.Tasks.Task.Delay(200);
}
return new { sun = sun.name, probes = probes.probePositions.Length, lightmaps = LightmapSettings.lightmaps.Length };
