using System.IO;
using System.Text.RegularExpressions;
using System.Xml;
using UnityEditor.Android;
using UnityEngine;

namespace ProjectBootstrap
{
    // What the Phone demo's Java side (Assets/Plugins/Android/PhoneScreen*.java) needs in the generated
    // Gradle project: the Shizuku client library, Shizuku's provider (through which the Shizuku app
    // hands this app its binder), the permission Shizuku checks, and visibility of the phone's
    // launchable apps for the app list (Android 11+ hides other packages otherwise).
    class PhoneScreenGradle : IPostGenerateGradleAndroidProject
    {
        const string k_AndroidNamespace = "http://schemas.android.com/apk/res/android";
        const string k_ShizukuVersion = "13.1.5";

        public int callbackOrder => 1;

        // path is the generated unityLibrary module.
        public void OnPostGenerateGradleAndroidProject(string path)
        {
            AddDependencies(Path.Combine(path, "build.gradle"));
            EditManifest(Path.Combine(path, "src", "main", "AndroidManifest.xml"));
            KeepClasses(path);
        }

        static void AddDependencies(string gradlePath)
        {
            var gradle = File.ReadAllText(gradlePath);
            if (gradle.Contains("dev.rikka.shizuku:api"))
                return;
            var lines = $"\n    implementation 'dev.rikka.shizuku:api:{k_ShizukuVersion}'\n" +
                        $"    implementation 'dev.rikka.shizuku:provider:{k_ShizukuVersion}'\n";
            var match = Regex.Match(gradle, @"^dependencies\s*\{", RegexOptions.Multiline);
            gradle = match.Success
                ? gradle.Insert(match.Index + match.Length, lines)
                : gradle + "\ndependencies {" + lines + "}\n";
            File.WriteAllText(gradlePath, gradle);
            Debug.Log("[PhoneScreen] Added the Shizuku dependencies to " + gradlePath);
        }

        static void EditManifest(string manifestPath)
        {
            var document = new XmlDocument();
            document.Load(manifestPath);
            var manifest = document.DocumentElement;

            AddPermission(document, manifest, "moe.shizuku.manager.permission.API_V23");

            if (manifest.GetElementsByTagName("queries").Count == 0)
            {
                var queries = document.CreateElement("queries");
                var intent = document.CreateElement("intent");
                var action = document.CreateElement("action");
                action.SetAttribute("name", k_AndroidNamespace, "android.intent.action.MAIN");
                var category = document.CreateElement("category");
                category.SetAttribute("name", k_AndroidNamespace, "android.intent.category.LAUNCHER");
                intent.AppendChild(action);
                intent.AppendChild(category);
                queries.AppendChild(intent);
                var shizuku = document.CreateElement("package");
                shizuku.SetAttribute("name", k_AndroidNamespace, "moe.shizuku.privileged.api");
                queries.AppendChild(shizuku);
                manifest.AppendChild(queries);
            }

            var application = manifest.GetElementsByTagName("application")[0] as XmlElement;
            if (application == null)
            {
                application = document.CreateElement("application");
                manifest.AppendChild(application);
            }
            var hasProvider = false;
            foreach (XmlElement provider in application.GetElementsByTagName("provider"))
                hasProvider |= provider.GetAttribute("name", k_AndroidNamespace) == "rikka.shizuku.ShizukuProvider";
            if (!hasProvider)
            {
                var provider = document.CreateElement("provider");
                provider.SetAttribute("name", k_AndroidNamespace, "rikka.shizuku.ShizukuProvider");
                provider.SetAttribute("authorities", k_AndroidNamespace, "${applicationId}.shizuku");
                provider.SetAttribute("multiprocess", k_AndroidNamespace, "false");
                provider.SetAttribute("enabled", k_AndroidNamespace, "true");
                provider.SetAttribute("exported", k_AndroidNamespace, "true");
                provider.SetAttribute("permission", k_AndroidNamespace, "android.permission.INTERACT_ACROSS_USERS_FULL");
                application.AppendChild(provider);
            }
            document.Save(manifestPath);
        }

        static void AddPermission(XmlDocument document, XmlElement manifest, string name)
        {
            foreach (XmlElement permission in manifest.GetElementsByTagName("uses-permission"))
            {
                if (permission.GetAttribute("name", k_AndroidNamespace) == name)
                    return;
            }
            var element = document.CreateElement("uses-permission");
            element.SetAttribute("name", k_AndroidNamespace, name);
            manifest.PrependChild(element);
        }

        // In case minification is on: the service is created by name in another process, and the
        // bridge is called by name from C#.
        static void KeepClasses(string path)
        {
            const string rules = "\n-keep class com.cardboardxr.phonescreen.** { *; }\n-keep class rikka.shizuku.** { *; }\n";
            foreach (var name in new[] { "proguard-unity.txt", "proguard-user.txt" })
            {
                var file = Path.Combine(path, name);
                if (File.Exists(file) && !File.ReadAllText(file).Contains("com.cardboardxr.phonescreen"))
                    File.AppendAllText(file, rules);
            }
        }
    }
}
