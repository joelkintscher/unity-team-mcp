// Create an animation clip with curves, looping and an event
var folder = "Assets/Examples";
Directory.CreateDirectory(folder);
var clip = new AnimationClip { frameRate = 30 };
// "" is the object with the Animator itself; children are named by their path below it, e.g. "Body/Lid".
var height = EditorCurveBinding.FloatCurve("", typeof(Transform), "m_LocalPosition.y");
AnimationUtility.SetEditorCurve(clip, height, new AnimationCurve(new Keyframe(0, 0), new Keyframe(0.5f, 0.4f), new Keyframe(1, 0)));
// Rotations as Euler angles
var turn = EditorCurveBinding.FloatCurve("", typeof(Transform), "localEulerAnglesRaw.y");
AnimationUtility.SetEditorCurve(clip, turn, AnimationCurve.Linear(0, 0, 1, 360));

var settings = AnimationUtility.GetAnimationClipSettings(clip);
settings.loopTime = true;
AnimationUtility.SetAnimationClipSettings(clip, settings);
AnimationUtility.SetAnimationEvents(clip, new[] { new AnimationEvent { time = 0.5f, functionName = "OnTop" } });
AssetDatabase.CreateAsset(clip, folder + "/Float.anim");
return new { clip.length, clip.isLooping, curves = AnimationUtility.GetCurveBindings(clip).Length, events = clip.events.Length };
