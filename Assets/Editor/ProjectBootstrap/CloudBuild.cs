using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;

namespace ProjectBootstrap
{
    // For Unity Build Automation (Unity's cloud build), which builds with its own pipeline from the
    // scenes in EditorBuildSettings rather than calling StereoBuilder.BuildAndroid. Set the build
    // target's Advanced settings > Pre-export method name to:
    //   ProjectBootstrap.CloudBuild.PreExport
    // It makes the Core scene and any missing demo scenes, as a local build does, lists them as the
    // build's scenes (Core first, as the app starts in it), and gives the app its own id so it
    // installs next to the released CardboardXR.
    public static class CloudBuild
    {
        const string AppId = "com.cardboardxr.phoneapps";

        public static void PreExport()
        {
            Debug.Log("[CloudBuild] Pre-export: making the scenes");
            var scenes = StereoBuilder.BuildScenes();
            EditorBuildSettings.scenes = scenes.Select(path => new EditorBuildSettingsScene(path, true)).ToArray();
            Debug.Log("[CloudBuild] Scenes: " + string.Join(", ", scenes));
            PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.Android, AppId);
            Debug.Log("[CloudBuild] App id " + AppId);
            AssetDatabase.SaveAssets();
        }
    }
}
