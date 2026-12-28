// Build a particle effect: smoke from a chimney
var o = new GameObject("Smoke", typeof(ParticleSystem));
Undo.RegisterCreatedObjectUndo(o, "Particles");
o.transform.rotation = Quaternion.Euler(-90, 0, 0); // The cone points along z.
var smoke = o.GetComponent<ParticleSystem>();
smoke.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear); // Some values cannot be changed while it plays.

// The modules are structs that write through to the system; there is nothing to assign back.
var main = smoke.main;
main.duration = 5;
main.startLifetime = new ParticleSystem.MinMaxCurve(3, 5);
main.startSpeed = new ParticleSystem.MinMaxCurve(0.6f, 1);
main.startSize = new ParticleSystem.MinMaxCurve(0.4f, 0.8f);
main.startRotation = new ParticleSystem.MinMaxCurve(0, Mathf.PI * 2); // Radians
main.simulationSpace = ParticleSystemSimulationSpace.World;
main.maxParticles = 100;
var emission = smoke.emission;
emission.rateOverTime = 8;
var shape = smoke.shape;
shape.shapeType = ParticleSystemShapeType.Cone;
shape.angle = 8;
shape.radius = 0.15f;
var size = smoke.sizeOverLifetime;
size.enabled = true;
size.size = new ParticleSystem.MinMaxCurve(1, AnimationCurve.EaseInOut(0, 0.4f, 1, 2.5f));
var color = smoke.colorOverLifetime;
color.enabled = true;
var gradient = new Gradient();
gradient.SetKeys(new[] { new GradientColorKey(Color.gray, 0), new GradientColorKey(Color.white, 1) },
    new[] { new GradientAlphaKey(0, 0), new GradientAlphaKey(0.5f, 0.2f), new GradientAlphaKey(0, 1) });
color.color = gradient;

var shader = Shader.Find("Universal Render Pipeline/Particles/Unlit") ?? Shader.Find("Particles/Standard Unlit");
Directory.CreateDirectory("Assets/Examples");
var material = new Material(shader);
AssetDatabase.CreateAsset(material, "Assets/Examples/Smoke.mat"); // Then make it transparent and give it a soft texture.
smoke.GetComponent<ParticleSystemRenderer>().sharedMaterial = material;

smoke.Simulate(2, true, true); // Shows the effect in the scene view without playing.
EditorSceneManager.MarkSceneDirty(o.scene);
return new { smoke.particleCount, shader = shader.name };
