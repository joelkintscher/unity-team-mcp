// Build the game for this computer and tell what makes it big
using UnityEditor.Build.Reporting;

// Takes minutes in a real project: pass a high timeout. Unity does nothing else meanwhile.
var scenes = EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).ToArray();
if (scenes.Length == 0) scenes = new[] { EditorSceneManager.GetActiveScene().path }; // It has to be saved.

var target = EditorUserBuildSettings.activeBuildTarget;
var ending = target == BuildTarget.StandaloneWindows64 ? ".exe" : target == BuildTarget.StandaloneOSX ? ".app" : "";
var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
{
    scenes = scenes,
    target = target,
    // Outside of Assets, or Unity imports the build. Library and Builds are usually ignored by git.
    locationPathName = $"Builds/{target}/{PlayerSettings.productName}{ending}",
    options = BuildOptions.None, // BuildOptions.Development for the profiler and readable errors.
});

return new
{
    result = report.summary.result.ToString(),
    path = report.summary.outputPath,
    mb = Math.Round(report.summary.totalSize / 1048576.0, 1),
    seconds = Math.Round(report.summary.totalTime.TotalSeconds),
    scenes,
    errors = report.steps.SelectMany(s => s.messages).Where(m => m.type == LogType.Error).Select(m => m.content).Distinct().Take(10),
    biggest = report.packedAssets.SelectMany(p => p.contents).GroupBy(c => c.sourceAssetPath)
        .Select(g => new { asset = g.Key, mb = Math.Round(g.Sum(c => (long)c.packedSize) / 1048576.0, 2) })
        .Where(a => a.mb >= 0.01).OrderByDescending(a => a.mb).Take(8),
};
