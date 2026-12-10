// Builds an AWSIM player with the CoPilot HUD (VwCopilotHud.cs) from the command line, e.g. Shinjuku:
//   Unity -batchmode -quit -projectPath ~/AWSIM -executeMethod VwCopilot.Build.Player \
//     -scene Assets/Awsim/Scenes/AutowareSimulationURPDemo.unity -out ~/AWSIM/builds/shinjuku/AWSIM-Demo.x86_64
// (awsim/unity/build.sh does the copying and this call.)
using System;
using UnityEditor;
using UnityEditor.Build.Reporting;

namespace VwCopilot
{
    public static class Build
    {
        public static void Player()
        {
            var args = Environment.GetCommandLineArgs();
            string Arg(string name) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
            var report = BuildPipeline.BuildPlayer(new[] { Arg("-scene") }, Arg("-out"), BuildTarget.StandaloneLinux64, BuildOptions.None);
            UnityEngine.Debug.Log("VwCopilot build: " + report.summary.result + " " + report.summary.totalSize / 1e6 + " MB");
            EditorApplication.Exit(report.summary.result == BuildResult.Succeeded ? 0 : 1);
        }
    }
}
