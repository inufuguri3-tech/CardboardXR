using CardboardXR.Demos;
using CardboardXR.Demos.Phone;
using UnityEditor;
using UnityEngine;

namespace ProjectBootstrap
{
    // Phone Apps: its app library entry and its starter scene (see DemoSetup). The build adds the
    // entry and makes the scene once, then never overwrites either.
    class PhoneSetup : DemoSetup
    {
        public override string Name => "Phone";
        public override int Order => 15;

        public override DemoCatalog.Entry Entry => new()
        {
            Id = "phone",
            Title = "Phone Apps",
            Description = "Use the phone's own apps, such as Roblox, the Play Store or a browser, on a big screen in the room. " +
                          "Look at the screen and pinch to touch it. Needs the Shizuku app, started.",
            Tagline = "Your phone's apps on a big screen",
            Icon = "smartphone",
            Tint = new Color(0.16f, 0.45f, 0.4f),
            Requirements = new DemoRequirements { SixDof = Need.On, Passthrough = Need.Any, Hands = Need.On },
        };

        public override void BuildScene(string folder)
        {
            var screen = StereoBuilder.CreateMaterial("Phone Screen", DemoAssets.Unlit, Color.white, null, 1f, folder);
            var demo = new GameObject("Phone Demo").AddComponent<PhoneDemo>();
            var serializedDemo = new SerializedObject(demo);
            serializedDemo.FindProperty("m_ScreenMaterial").objectReferenceValue = screen;
            serializedDemo.ApplyModifiedPropertiesWithoutUndo();

            // A dark floor with a faint grid every half meter, which passthrough hides.
            var environment = DemoAssets.Environment();
            var grid = StereoBuilder.SaveAsset(DemoAssets.CreateGridTexture(), $"{folder}/Grid.asset");
            const float floorSize = 30f;
            DemoAssets.Floor(environment.transform,
                StereoBuilder.CreateMaterial("Phone Floor", DemoAssets.Unlit, Color.white, grid, floorSize / 0.5f, folder), floorSize);
        }
    }
}
