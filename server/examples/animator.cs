// Build an animator controller: parameters, a blend tree, states and transitions
using UnityEditor.Animations;
var folder = "Assets/Examples";
Directory.CreateDirectory(folder);
AnimationClip Clip(string name) // Normally: AssetDatabase.LoadAllAssetsAtPath("....fbx").OfType<AnimationClip>()
{
    var clip = new AnimationClip { name = name };
    AssetDatabase.CreateAsset(clip, $"{folder}/{name}.anim");
    return clip;
}
var controller = AnimatorController.CreateAnimatorControllerAtPath(folder + "/Hero.controller");
controller.AddParameter("Speed", AnimatorControllerParameterType.Float);
controller.AddParameter("Attack", AnimatorControllerParameterType.Trigger);

var move = controller.CreateBlendTreeInController("Move", out var tree); // The first state is the default state.
tree.blendType = BlendTreeType.Simple1D;
tree.blendParameter = "Speed";
tree.useAutomaticThresholds = false;
tree.AddChild(Clip("Idle"), 0);
tree.AddChild(Clip("Walk"), 1.5f);
tree.AddChild(Clip("Run"), 5);

var machine = controller.layers[0].stateMachine;
var attack = machine.AddState("Attack");
attack.motion = Clip("Attack");
var start = machine.AddAnyStateTransition(attack);
start.AddCondition(AnimatorConditionMode.If, 0, "Attack");
start.duration = 0.1f;
start.canTransitionToSelf = false;
var back = attack.AddTransition(move);
back.hasExitTime = true;
back.exitTime = 0.9f;
back.duration = 0.15f;

// controller.layers returns copies: change one, then assign the whole array.
controller.AddLayer("Upper body");
var layers = controller.layers;
layers[1].defaultWeight = 1;
controller.layers = layers;
EditorUtility.SetDirty(controller);
AssetDatabase.SaveAssets();
return new { states = machine.states.Select(s => s.state.name), start = machine.defaultState.name, layers = controller.layers.Length };
