using System;
using Unity.Collections;
using UnityEngine;

namespace CardboardXR.Demos.Phone
{
    // The C# side of Assets/Plugins/Android/PhoneScreenBridge.java: the phone's other apps on a
    // virtual display made through Shizuku, its frames copied into a buffer this owns, and touches
    // and keys sent back. Does nothing outside Android players.
    public sealed class PhoneScreenNative : IDisposable
    {
        public const int ActionDown = 0;
        public const int ActionUp = 1;
        public const int ActionMove = 2;
        public const int KeyBack = 4;

        public readonly int Width;
        public readonly int Height;
        public readonly int Dpi;

        NativeArray<byte> m_Pixels;

#if UNITY_ANDROID && !UNITY_EDITOR
        const string k_Bridge = "com.cardboardxr.phonescreen.PhoneScreenBridge";
        readonly AndroidJavaClass m_Class;
        readonly AndroidJavaObject m_Activity;
        IntPtr m_Buffer;
        IntPtr m_CopyMethod;
        readonly jvalue[] m_CopyArgs = new jvalue[1];
#endif

        public PhoneScreenNative(int width, int height, int dpi)
        {
            Width = width;
            Height = height;
            Dpi = dpi;
            m_Pixels = new NativeArray<byte>(width * height * 4, Allocator.Persistent);
#if UNITY_ANDROID && !UNITY_EDITOR
            m_Class = new AndroidJavaClass(k_Bridge);
            using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
            m_Activity = player.GetStatic<AndroidJavaObject>("currentActivity");
            var local = AndroidJNI.NewDirectByteBuffer(m_Pixels);
            m_Buffer = AndroidJNI.NewGlobalRef(local);
            AndroidJNI.DeleteLocalRef(local);
            m_CopyMethod = AndroidJNI.GetStaticMethodID(m_Class.GetRawClass(), "copyFrame", "(Ljava/nio/ByteBuffer;)Z");
            m_CopyArgs[0] = new jvalue { l = m_Buffer };
#endif
        }

        public NativeArray<byte> Pixels => m_Pixels;

        public static bool Supported =>
#if UNITY_ANDROID && !UNITY_EDITOR
            true;
#else
            false;
#endif

        // idle, no_shizuku, need_permission, denied, binding, ready, error
        public string State =>
#if UNITY_ANDROID && !UNITY_EDITOR
            m_Class.CallStatic<string>("state");
#else
            "unsupported";
#endif

        public string Error =>
#if UNITY_ANDROID && !UNITY_EDITOR
            m_Class.CallStatic<string>("error");
#else
            "Only works on an Android phone.";
#endif

        public void Start()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            m_Class.CallStatic("start", m_Activity, Width, Height, Dpi);
#endif
        }

        public void Stop()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            m_Class.CallStatic("stop", m_Activity);
#endif
        }

        public void OpenShizuku()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            m_Class.CallStatic("openShizuku", m_Activity);
#endif
        }

        // Copies the newest frame into Pixels, bottom row first. True if there was a new one.
        public bool CopyFrame()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (m_CopyMethod == IntPtr.Zero)
                return false;
            return AndroidJNI.CallStaticBooleanMethod(m_Class.GetRawClass(), m_CopyMethod, m_CopyArgs);
#else
            return false;
#endif
        }

        // "label\tpackage" pairs of the phone's launchable apps.
        public (string label, string package)[] ListApps()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            var text = m_Class.CallStatic<string>("listApps", m_Activity);
#else
            var text = "";
#endif
            if (string.IsNullOrEmpty(text))
                return Array.Empty<(string, string)>();
            var lines = text.Split('\n');
            var apps = new System.Collections.Generic.List<(string, string)>(lines.Length);
            foreach (var line in lines)
            {
                var tab = line.IndexOf('\t');
                if (tab > 0)
                    apps.Add((line.Substring(0, tab), line.Substring(tab + 1)));
            }
            return apps.ToArray();
        }

        public string Launch(string package)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return m_Class.CallStatic<string>("launch", package);
#else
            return "unsupported";
#endif
        }

        // x and y in display pixels from the top left.
        public void Touch(int action, float x, float y)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            m_Class.CallStatic("touch", action, x, y);
#endif
        }

        public void Key(int keyCode)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            m_Class.CallStatic("key", keyCode);
#endif
        }

        public void Dispose()
        {
            Stop();
#if UNITY_ANDROID && !UNITY_EDITOR
            m_CopyMethod = IntPtr.Zero;
            if (m_Buffer != IntPtr.Zero)
                AndroidJNI.DeleteGlobalRef(m_Buffer);
            m_Buffer = IntPtr.Zero;
            m_Class?.Dispose();
            m_Activity?.Dispose();
#endif
            if (m_Pixels.IsCreated)
                m_Pixels.Dispose();
        }
    }
}
