using System.Collections.Generic;
using CardboardXR.Hands;
using CardboardXR.UI;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;

namespace CardboardXR.Demos.Phone
{
    // Phone Apps: the phone's own apps (Roblox, the Play Store, a browser...) on a big screen floating
    // in the room. They run on a virtual display that Shizuku lets this app make as the shell user
    // (see PhoneScreenBridge.java); each frame is copied onto the screen here. Look at the screen
    // and pinch (or tap the phone) to touch it; keep pinching and turn your head to drag or scroll.
    // Needs the Shizuku app installed and started. Logs [Phone].
    // While a hand is tracked, it aims instead of the head: the ray runs from the eyes through the
    // index finger's knuckle, which, unlike the fingertips, stays put as the fingers close, so a pinch
    // touches where the hand was pointing. A dot shows where. When the hand is lost, the head aims again.
    // Runs after the head pose (−90) and before the gaze pointer (0), so the gaze uses this frame's ray.
    [DefaultExecutionOrder(-50)]
    public class PhoneDemo : Demo, IPinchHandler
    {
        // MediaPipe's index finger knuckle (metacarpophalangeal joint).
        const int k_IndexKnuckle = 5;
        // How long the hand can be lost, in seconds, before the head aims again.
        const float k_HandLostSeconds = 0.3f;
        // The aim's smoothing time constant, in seconds: steadies tracking jitter.
        const float k_AimSmoothSeconds = 0.06f;
        const float k_CursorDegrees = 0.9f;
        static readonly Color k_CursorReady = Color.white;
        static readonly Color k_CursorPinching = new(1f, 0.85f, 0.2f);

        const int k_Width = 1280;
        const int k_Height = 720;
        const int k_Dpi = 220;
        const float k_ScreenDistance = 2f;
        const float k_ScreenWidth = 2.2f;
        const int k_AppsPerPage = 12;

        // Opened first when they're on the phone.
        static readonly string[] s_Favorites = { "com.roblox.client", "com.android.vending", "com.android.chrome" };

        [SerializeField] Material m_ScreenMaterial;

        CoreServices m_Core;
        PhoneScreenNative m_Native;
        Texture2D m_Texture;
        Material m_Material;
        GameObject m_Screen;
        MeshCollider m_Collider;
        RectTransform m_Toolbar;
        RectTransform m_AppPanel;
        RectTransform m_AppGrid;
        TMP_Text m_Status;
        TMP_Text m_PageLabel;
        M3Button m_ConnectButton;
        readonly List<(string label, string package)> m_Apps = new();
        int m_Page;
        string m_LastState;
        bool m_Touching;
        Vector2 m_TouchPixel;
        float m_NextStatePoll;
        int m_Frames;
        Renderer m_Cursor;
        Material m_CursorMaterial;
        Vector3 m_AimDirection;
        float m_HandLastSeen = float.NegativeInfinity;
        bool m_HandAiming;

        public override void OnDemoEnter(CoreServices core)
        {
            m_Core = core;
            core.Placer.ObjectPrefab = null;
            PinchRouter.Handler = this;
            m_Native = new PhoneScreenNative(k_Width, k_Height, k_Dpi);
            m_Texture = new Texture2D(k_Width, k_Height, TextureFormat.RGBA32, false, false)
            {
                name = "Phone Screen",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
            };
            ClearTexture();
            BuildScreen();
            BuildToolbar();
            BuildAppPanel();
            BuildCursor();
            Recenter();
            Debug.Log("[Phone] Ready");
            Connect();
        }

        public override void OnDemoExit(CoreServices core)
        {
            if (ReferenceEquals(PinchRouter.Handler, this))
                PinchRouter.Clear();
            if (core.Gaze != null)
                core.Gaze.RayOverride = null;
            m_HandAiming = false;
            EndTouch();
            if (m_CursorMaterial != null)
                Destroy(m_CursorMaterial);
            m_Native?.Dispose();
            m_Native = null;
            if (m_Texture != null)
                Destroy(m_Texture);
            if (m_Material != null)
                Destroy(m_Material);
            Debug.Log($"[Phone] Leaving after {m_Frames} frames");
        }

        void OnDestroy()
        {
            m_Native?.Dispose();
            m_Native = null;
        }

        void Update()
        {
            if (m_Native == null)
                return;
            UpdateHandAim();
            if (m_Native.CopyFrame())
            {
                m_Texture.LoadRawTextureData(m_Native.Pixels);
                m_Texture.Apply(false);
                m_Frames++;
            }
            if (m_Touching && TryGetPixel(out var pixel) && (pixel - m_TouchPixel).sqrMagnitude > 1f)
            {
                m_TouchPixel = pixel;
                m_Native.Touch(PhoneScreenNative.ActionMove, pixel.x, pixel.y);
            }
            if (Time.unscaledTime >= m_NextStatePoll)
            {
                m_NextStatePoll = Time.unscaledTime + 0.5f;
                UpdateStatus();
            }
        }

        void LateUpdate()
        {
            if (m_Cursor == null)
                return;
            // On whatever the gaze pointer found along the hand's ray, this frame.
            var gaze = m_Core != null ? m_Core.Gaze : null;
            var shown = m_HandAiming && gaze != null && gaze.RayOverride.HasValue && gaze.Target != null;
            m_Cursor.enabled = shown;
            if (!shown)
                return;
            var ray = gaze.RayOverride.Value;
            var distance = gaze.TargetDistance;
            var dot = m_Cursor.transform;
            // Just short of the surface, so it isn't buried in it.
            dot.position = ray.GetPoint(Mathf.Max(0.05f, distance - 0.01f));
            dot.localScale = Vector3.one * (2f * distance * Mathf.Tan(k_CursorDegrees * Mathf.Deg2Rad / 2f));
            m_CursorMaterial.color = m_Touching ? k_CursorPinching : k_CursorReady;
        }

        // --- Input ---------------------------------------------------------------------------

        // Points the gaze along the hand's ray while a hand is tracked, and back at the head when not.
        void UpdateHandAim()
        {
            var gaze = m_Core != null ? m_Core.Gaze : null;
            if (gaze == null)
                return;
            var tracker = m_Core.HandTracker;
            var now = Time.unscaledTime;
            var eyes = gaze.transform.position;
            if (tracker != null && tracker.isActiveAndEnabled && tracker.IsTracking && !tracker.IsPaused)
            {
                var toKnuckle = tracker.Joints[k_IndexKnuckle] - eyes;
                if (toKnuckle.sqrMagnitude > 1e-4f)
                {
                    var direction = toKnuckle.normalized;
                    var lost = now - m_HandLastSeen > k_HandLostSeconds;
                    m_AimDirection = lost
                        ? direction
                        : Vector3.Slerp(m_AimDirection, direction, 1f - Mathf.Exp(-Time.unscaledDeltaTime / k_AimSmoothSeconds));
                    m_HandLastSeen = now;
                }
            }

            var aiming = now - m_HandLastSeen <= k_HandLostSeconds;
            if (aiming != m_HandAiming)
            {
                m_HandAiming = aiming;
                Debug.Log(aiming ? "[Phone] Hand aims" : "[Phone] Head aims");
            }
            gaze.RayOverride = aiming ? new Ray(eyes, m_AimDirection) : null;
        }

        public bool TryBeginPinch(GameObject gazeTarget, PinchSource source)
        {
            if (gazeTarget != m_Screen)
                return false;
            BeginTouch();
            return true;
        }

        public void EndPinch() => EndTouch();

        // A tap on the phone's screen (the viewer's button) with the gaze on the virtual screen.
        internal void BeginTouch()
        {
            if (m_Native == null || m_LastState != "ready" || !TryGetPixel(out var pixel))
                return;
            EndTouch();
            m_Touching = true;
            m_TouchPixel = pixel;
            m_Native.Touch(PhoneScreenNative.ActionDown, pixel.x, pixel.y);
        }

        internal void EndTouch()
        {
            if (!m_Touching)
                return;
            m_Touching = false;
            m_Native?.Touch(PhoneScreenNative.ActionUp, m_TouchPixel.x, m_TouchPixel.y);
        }

        // Where the gaze (or the hand's ray) meets the screen, in display pixels from the top left.
        bool TryGetPixel(out Vector2 pixel)
        {
            pixel = default;
            if (m_Collider == null || m_Core == null)
                return false;
            var gaze = m_Core.Gaze;
            var ray = gaze.RayOverride ?? new Ray(gaze.transform.position, gaze.transform.forward);
            if (!m_Collider.Raycast(ray, out var hit, 30f))
                return false;
            var uv = hit.textureCoord;
            pixel = new Vector2(Mathf.Clamp01(uv.x) * k_Width, (1f - Mathf.Clamp01(uv.y)) * k_Height);
            return true;
        }

        // --- Connection ----------------------------------------------------------------------

        void Connect()
        {
            if (m_Native == null)
                return;
            var state = m_Native.State;
            if (state == "no_shizuku")
            {
                m_Native.OpenShizuku();
                Debug.Log("[Phone] Opening Shizuku so it can be started");
            }
            m_Native.Start();
            Debug.Log("[Phone] Connecting");
        }

        void UpdateStatus()
        {
            var state = m_Native.State;
            if (state == m_LastState)
                return;
            m_LastState = state;
            Debug.Log($"[Phone] State {state} {m_Native.Error}");
            m_Status.text = state switch
            {
                "ready" => "Connected. Point your hand at the screen and pinch to touch it.",
                "binding" => "Starting the screen...",
                "need_permission" => "Take the phone out and allow CardboardXR in Shizuku's dialog.",
                "denied" => "Shizuku permission denied. Tap Connect to ask again.",
                "no_shizuku" => m_Native.Error + " Then tap Connect.",
                "unsupported" => "Only works in the Android app.",
                "idle" => "Tap Connect.",
                _ => "Error: " + m_Native.Error,
            };
            m_ConnectButton.Interactable = state != "ready" && state != "binding";
            if (state == "ready")
            {
                ShowApps(true);
            }
        }

        void Launch(string package, string label)
        {
            var output = m_Native.Launch(package);
            Debug.Log($"[Phone] Opened {package}: {output}");
            m_Status.text = $"Opening {label}...";
            ShowApps(false);
        }

        // --- Screen and panels -----------------------------------------------------------------

        void ClearTexture()
        {
            var pixels = m_Native.Pixels;
            for (var i = 0; i < pixels.Length; i += 4)
            {
                pixels[i] = 16;
                pixels[i + 1] = 18;
                pixels[i + 2] = 24;
                pixels[i + 3] = 255;
            }
            m_Texture.LoadRawTextureData(pixels);
            m_Texture.Apply(false);
        }

        void BuildScreen()
        {
            m_Screen = GameObject.CreatePrimitive(PrimitiveType.Quad);
            m_Screen.name = "Phone Screen";
            m_Screen.transform.SetParent(transform, false);
            m_Screen.transform.localScale = new Vector3(k_ScreenWidth, k_ScreenWidth * k_Height / k_Width, 1f);
            m_Collider = m_Screen.GetComponent<MeshCollider>();
            var renderer = m_Screen.GetComponent<MeshRenderer>();
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            m_Material = m_ScreenMaterial != null
                ? new Material(m_ScreenMaterial)
                : new Material(Shader.Find("Universal Render Pipeline/Unlit"));
            m_Material.name = "Phone Screen";
            m_Material.mainTexture = m_Texture;
            m_Material.color = Color.white;
            renderer.sharedMaterial = m_Material;
            m_Screen.AddComponent<PhoneScreenTouch>().Demo = this;
        }

        // The dot where the hand points: white, and yellow while touching the screen.
        void BuildCursor()
        {
            var cursor = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            cursor.name = "Phone Hand Cursor";
            Destroy(cursor.GetComponent<Collider>());
            cursor.transform.SetParent(transform, false);
            m_Cursor = cursor.GetComponent<Renderer>();
            // A copy of the screen's unlit material, without its texture.
            m_CursorMaterial = new Material(m_Material)
            {
                name = "Phone Hand Cursor",
                mainTexture = null,
                color = k_CursorReady,
                // Drawn over the screen and the panels.
                renderQueue = 3150,
            };
            m_Cursor.sharedMaterial = m_CursorMaterial;
            m_Cursor.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            m_Cursor.receiveShadows = false;
            m_Cursor.enabled = false;
        }

        void BuildToolbar()
        {
            m_Toolbar = WorldUi.Panel("Phone Toolbar", transform, new Vector2(860f, 128f), k_ScreenDistance);
            m_Status = M3.Text("Status", m_Toolbar, "", M3Theme.Type.BodyLarge, new Vector2(0f, 30f), new Vector2(820f, 48f));
            const float y = -30f;
            m_ConnectButton = M3.Button("Connect", m_Toolbar, "Connect", M3Button.Variant.Filled, new Vector2(-300f, y), Connect,
                "smartphone", 180f);
            M3.Button("Apps", m_Toolbar, "Apps", M3Button.Variant.Tonal, new Vector2(-100f, y), () => ShowApps(!m_AppPanel.gameObject.activeSelf),
                "apps", 160f);
            M3.Button("Back", m_Toolbar, "Back", M3Button.Variant.Tonal, new Vector2(80f, y),
                () => m_Native?.Key(PhoneScreenNative.KeyBack), "chevron_left", 160f);
            M3.Button("Recenter", m_Toolbar, "Recenter", M3Button.Variant.Outlined, new Vector2(280f, y), Recenter, "my_location", 200f);
        }

        void BuildAppPanel()
        {
            m_AppPanel = WorldUi.Panel("Phone Apps", transform, new Vector2(820f, 400f), k_ScreenDistance - 0.3f);
            M3.Text("Title", m_AppPanel, "Open an app", M3Theme.Type.TitleLarge, new Vector2(-250f, 170f), new Vector2(300f, 40f),
                alignment: TextAlignmentOptions.Left);
            M3.IconButton("Close", m_AppPanel, "close", M3Button.Variant.Text, new Vector2(370f, 170f), () => ShowApps(false));
            m_AppGrid = WorldUi.CreateGroup("Grid", m_AppPanel);
            M3.IconButton("Previous", m_AppPanel, "chevron_left", M3Button.Variant.Tonal, new Vector2(-120f, -165f), () => Page(-1));
            m_PageLabel = M3.Text("Page", m_AppPanel, "", M3Theme.Type.BodyLarge, new Vector2(0f, -165f), new Vector2(160f, 40f));
            M3.IconButton("Next", m_AppPanel, "chevron_right", M3Button.Variant.Tonal, new Vector2(120f, -165f), () => Page(1));
            m_AppPanel.gameObject.SetActive(false);
        }

        void ShowApps(bool show)
        {
            if (show)
            {
                LoadApps();
                FillPage();
            }
            m_AppPanel.gameObject.SetActive(show);
        }

        static readonly Dictionary<string, string> s_KnownNames = new()
        {
            ["com.roblox.client"] = "Roblox",
            ["com.android.vending"] = "Play Store",
            ["com.android.chrome"] = "Chrome",
            ["com.google.android.youtube"] = "YouTube",
            ["com.android.settings"] = "Settings",
            ["com.google.android.apps.photos"] = "Photos",
            ["com.google.android.gm"] = "Gmail",
            ["com.google.android.apps.maps"] = "Maps",
            ["com.google.android.googlequicksearchbox"] = "Google",
            ["com.sec.android.app.sbrowser"] = "Samsung Internet",
            ["org.mozilla.firefox"] = "Firefox",
            ["com.discord"] = "Discord",
            ["jp.naver.line.android"] = "LINE",
            ["com.twitter.android"] = "X",
            ["com.instagram.android"] = "Instagram",
            ["com.zhiliaoapp.musically"] = "TikTok",
            ["com.mojang.minecraftpe"] = "Minecraft",
            ["com.netflix.mediaclient"] = "Netflix",
            ["com.amazon.avod.thirdpartyclient"] = "Prime Video",
            ["com.spotify.music"] = "Spotify",
        };

        // The app's label if the UI font can draw it (it has Latin letters only, no Japanese), or else
        // a known English name, or else a name made from the package.
        static string DisplayName(string label, string package)
        {
            if (s_KnownNames.TryGetValue(package, out var known))
                return known;
            var drawable = !string.IsNullOrWhiteSpace(label);
            foreach (var c in label ?? "")
                drawable &= c < 0x250;
            if (drawable)
                return label;
            var parts = package.Split('.');
            var name = parts[^1];
            if ((name == "android" || name == "client" || name == "app") && parts.Length > 1)
                name = parts[^2];
            return name.Length > 0 ? char.ToUpperInvariant(name[0]) + name.Substring(1) : package;
        }

        void LoadApps()
        {
            m_Apps.Clear();
            var all = m_Native.ListApps();
            for (var i = 0; i < all.Length; i++)
                all[i].label = DisplayName(all[i].label, all[i].package);
            foreach (var favorite in s_Favorites)
            {
                foreach (var app in all)
                {
                    if (app.package == favorite)
                        m_Apps.Add(app);
                }
            }
            foreach (var app in all)
            {
                if (System.Array.IndexOf(s_Favorites, app.package) < 0)
                    m_Apps.Add(app);
            }
            Debug.Log($"[Phone] {m_Apps.Count} apps");
        }

        void Page(int delta)
        {
            var pages = Mathf.Max(1, (m_Apps.Count + k_AppsPerPage - 1) / k_AppsPerPage);
            m_Page = (m_Page + delta + pages) % pages;
            FillPage();
        }

        void FillPage()
        {
            for (var i = m_AppGrid.childCount - 1; i >= 0; i--)
                Destroy(m_AppGrid.GetChild(i).gameObject);
            var pages = Mathf.Max(1, (m_Apps.Count + k_AppsPerPage - 1) / k_AppsPerPage);
            m_Page = Mathf.Clamp(m_Page, 0, pages - 1);
            m_PageLabel.text = m_Apps.Count == 0 ? "No apps" : $"{m_Page + 1} / {pages}";
            const float columnWidth = 250f;
            const float rowHeight = 64f;
            for (var slot = 0; slot < k_AppsPerPage; slot++)
            {
                var index = m_Page * k_AppsPerPage + slot;
                if (index >= m_Apps.Count)
                    break;
                var (label, package) = m_Apps[index];
                var column = slot % 3;
                var row = slot / 3;
                var position = new Vector2((column - 1) * (columnWidth + 12f), 105f - row * rowHeight);
                M3.Button(package, m_AppGrid, label, M3Button.Variant.Tonal, position, () => Launch(package, label), null, columnWidth);
            }
        }

        // Puts the screen ahead at eye height, and the toolbar under it, facing the user.
        void Recenter()
        {
            var head = m_Core.Head;
            var flat = Vector3.ProjectOnPlane(head.forward, Vector3.up);
            var yaw = flat.sqrMagnitude > 1e-4f ? Quaternion.LookRotation(flat.normalized) : Quaternion.identity;
            var position = head.position + yaw * Vector3.forward * k_ScreenDistance;
            m_Screen.transform.SetPositionAndRotation(position, yaw);
            var height = k_ScreenWidth * k_Height / k_Width;
            var toolbarPosition = position - Vector3.up * (height / 2f + 0.16f);
            m_Toolbar.SetPositionAndRotation(toolbarPosition, Quaternion.LookRotation(toolbarPosition - head.position, Vector3.up));
            var appPosition = head.position + yaw * Vector3.forward * (k_ScreenDistance - 0.3f);
            m_AppPanel.SetPositionAndRotation(appPosition, Quaternion.LookRotation(appPosition - head.position, Vector3.up));
            Debug.Log("[Phone] Recentered");
        }
    }

    // Screen taps (the viewer's button) on the virtual screen become touches; pinches go through
    // PhoneDemo.TryBeginPinch instead. A touch surface, so holding the tap to drag or scroll doesn't
    // recenter the view, which turned the whole room a second into every long touch.
    public class PhoneScreenTouch : MonoBehaviour, IPointerDownHandler, IPointerUpHandler, CardboardXR.Interaction.IGazeTouchSurface
    {
        public PhoneDemo Demo { get; set; }

        public void OnPointerDown(PointerEventData eventData) => Demo?.BeginTouch();

        public void OnPointerUp(PointerEventData eventData) => Demo?.EndTouch();
    }
}
