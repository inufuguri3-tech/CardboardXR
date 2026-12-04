package com.cardboardxr.phonescreen;

import android.annotation.SuppressLint;
import android.content.AttributionSource;
import android.content.Context;
import android.content.ContextWrapper;
import android.hardware.display.DisplayManager;
import android.hardware.display.VirtualDisplay;
import android.os.Binder;
import android.os.Build;
import android.os.Parcel;
import android.os.RemoteException;
import android.os.SystemClock;
import android.util.Log;
import android.view.InputDevice;
import android.view.InputEvent;
import android.view.KeyCharacterMap;
import android.view.KeyEvent;
import android.view.MotionEvent;
import android.view.Surface;

import java.io.BufferedReader;
import java.io.InputStreamReader;
import java.lang.reflect.Method;

// Runs in a separate process as the shell user (uid 2000), started by Shizuku as a "user service".
// The shell user may create a trusted, public virtual display, start any app's activity on it and
// inject touches into it, which an ordinary app may not. The app (PhoneScreenBridge) hands over the
// Surface of an ImageReader; the virtual display draws into it, and the app copies each frame into
// a Unity texture. The protocol is a plain Binder with the TX_* codes below, so no AIDL is needed.
// Nothing here may touch Unity classes: this class is loaded on its own in the shell process.
public class PhoneScreenService extends Binder {
    static final String TAG = "PhoneScreenService";
    static final String DESCRIPTOR = "com.cardboardxr.phonescreen.IPhoneScreen";

    public static final int TX_CREATE = 1;   // in: Surface, w, h, dpi -> out: displayId or -1, error
    public static final int TX_LAUNCH = 2;   // in: component "pkg/.Activity" -> out: am output
    public static final int TX_TOUCH = 3;    // in: action, x, y
    public static final int TX_KEY = 4;      // in: keycode
    public static final int TX_RELEASE = 5;  // tears down the display
    public static final int TX_RESIZE = 6;   // in: w, h, dpi (unused for now)
    // Shizuku calls this transaction to stop a user service (the AIDL convention's "destroy").
    public static final int TX_DESTROY = 16777114;

    // android.hardware.display.DisplayManager's VIRTUAL_DISPLAY_FLAG_*, some of them hidden.
    static final int FLAG_PUBLIC = 1;
    static final int FLAG_OWN_CONTENT_ONLY = 1 << 3;
    static final int FLAG_SUPPORTS_TOUCH = 1 << 6;
    static final int FLAG_ROTATES_WITH_CONTENT = 1 << 7;
    static final int FLAG_DESTROY_CONTENT_ON_REMOVAL = 1 << 8;
    static final int FLAG_SHOULD_SHOW_SYSTEM_DECORATIONS = 1 << 9;
    static final int FLAG_TRUSTED = 1 << 10;
    static final int FLAG_OWN_DISPLAY_GROUP = 1 << 11;
    static final int FLAG_ALWAYS_UNLOCKED = 1 << 12;
    static final int FLAG_TOUCH_FEEDBACK_DISABLED = 1 << 13;
    static final int FLAG_OWN_FOCUS = 1 << 14;
    static final int FLAG_DEVICE_DISPLAY_GROUP = 1 << 15;

    final Context m_Context;
    VirtualDisplay m_Display;
    int m_DisplayId = -1;
    long m_DownTime;
    float m_LastX, m_LastY;
    boolean m_Down;

    Object m_InputManager;
    Method m_Inject;
    Method m_SetDisplayId;
    boolean m_InjectReady;
    boolean m_InjectTried;

    // Shizuku 13+ passes a Context when the class has this constructor.
    public PhoneScreenService(Context context) {
        m_Context = context;
        Log.i(TAG, "Started with a context, uid " + android.os.Process.myUid());
    }

    public PhoneScreenService() {
        m_Context = systemContext();
        Log.i(TAG, "Started without a context, uid " + android.os.Process.myUid());
    }

    @SuppressLint("PrivateApi")
    static Context systemContext() {
        try {
            Class<?> activityThread = Class.forName("android.app.ActivityThread");
            Object thread = activityThread.getMethod("currentActivityThread").invoke(null);
            if (thread == null)
                thread = activityThread.getMethod("systemMain").invoke(null);
            return (Context) activityThread.getMethod("getSystemContext").invoke(thread);
        } catch (Throwable t) {
            Log.e(TAG, "No system context", t);
            return null;
        }
    }

    @Override
    protected boolean onTransact(int code, Parcel data, Parcel reply, int flags) throws RemoteException {
        if (code == TX_DESTROY) {
            release();
            System.exit(0);
            return true;
        }
        if (code < TX_CREATE || code > TX_RESIZE)
            return super.onTransact(code, data, reply, flags);
        data.enforceInterface(DESCRIPTOR);
        try {
            switch (code) {
                case TX_CREATE: {
                    Surface surface = Surface.CREATOR.createFromParcel(data);
                    int w = data.readInt(), h = data.readInt(), dpi = data.readInt();
                    String error = create(surface, w, h, dpi);
                    reply.writeNoException();
                    reply.writeInt(m_DisplayId);
                    reply.writeString(error);
                    return true;
                }
                case TX_LAUNCH: {
                    String component = data.readString();
                    String output = launch(component);
                    reply.writeNoException();
                    reply.writeString(output);
                    return true;
                }
                case TX_TOUCH: {
                    int action = data.readInt();
                    float x = data.readFloat(), y = data.readFloat();
                    touch(action, x, y);
                    reply.writeNoException();
                    return true;
                }
                case TX_KEY: {
                    key(data.readInt());
                    reply.writeNoException();
                    return true;
                }
                case TX_RELEASE: {
                    release();
                    reply.writeNoException();
                    return true;
                }
                default:
                    reply.writeNoException();
                    return true;
            }
        } catch (Throwable t) {
            Log.e(TAG, "Transaction " + code + " failed", t);
            reply.writeException(new IllegalStateException(t.toString()));
            return true;
        }
    }

    // A context that says it's the shell package, which the shell uid owns, as scrcpy does: the
    // display service checks that the calling package belongs to the calling uid.
    static class ShellContext extends ContextWrapper {
        ShellContext(Context base) { super(base); }

        @Override public String getPackageName() { return "com.android.shell"; }

        @Override public String getOpPackageName() { return "com.android.shell"; }

        @Override
        public AttributionSource getAttributionSource() {
            if (Build.VERSION.SDK_INT >= 31)
                return new AttributionSource.Builder(2000).setPackageName("com.android.shell").build();
            return super.getAttributionSource();
        }

        @Override public Context getApplicationContext() { return this; }
    }

    String create(Surface surface, int w, int h, int dpi) {
        release();
        int base = FLAG_PUBLIC | FLAG_OWN_CONTENT_ONLY | FLAG_SUPPORTS_TOUCH | FLAG_ROTATES_WITH_CONTENT
                | FLAG_DESTROY_CONTENT_ON_REMOVAL | FLAG_SHOULD_SHOW_SYSTEM_DECORATIONS;
        int full = base;
        if (Build.VERSION.SDK_INT >= 33)
            full |= FLAG_TRUSTED | FLAG_OWN_DISPLAY_GROUP | FLAG_ALWAYS_UNLOCKED | FLAG_TOUCH_FEEDBACK_DISABLED;
        if (Build.VERSION.SDK_INT >= 34)
            full |= FLAG_OWN_FOCUS | FLAG_DEVICE_DISPLAY_GROUP;
        int[] attempts = { full, base, FLAG_PUBLIC | FLAG_OWN_CONTENT_ONLY | FLAG_DESTROY_CONTENT_ON_REMOVAL };
        StringBuilder errors = new StringBuilder();
        for (int flags : attempts) {
            try {
                DisplayManager manager = displayManager();
                m_Display = manager.createVirtualDisplay("CardboardXR Phone Screen", w, h, dpi, surface, flags);
                if (m_Display != null) {
                    m_DisplayId = m_Display.getDisplay().getDisplayId();
                    Log.i(TAG, "Display " + m_DisplayId + " " + w + "x" + h + " @" + dpi + " flags 0x" + Integer.toHexString(flags));
                    return null;
                }
            } catch (Throwable t) {
                Log.w(TAG, "createVirtualDisplay flags 0x" + Integer.toHexString(flags) + " failed", t);
                errors.append(t.toString()).append('\n');
            }
        }
        return errors.length() > 0 ? errors.toString() : "createVirtualDisplay returned null";
    }

    DisplayManager displayManager() throws Exception {
        Context shell = new ShellContext(m_Context);
        // DisplayManager(Context) is hidden; construct it directly so it keeps the shell context.
        java.lang.reflect.Constructor<DisplayManager> constructor = DisplayManager.class.getDeclaredConstructor(Context.class);
        constructor.setAccessible(true);
        return constructor.newInstance(shell);
    }

    String launch(String component) {
        if (m_DisplayId < 0)
            return "No display";
        // NEW_TASK | MULTIPLE_TASK so an app already open on the phone's own screen opens again here.
        return run(new String[] { "am", "start", "--display", String.valueOf(m_DisplayId),
                "-f", "0x18000000", "-n", component });
    }

    static String run(String[] command) {
        StringBuilder output = new StringBuilder();
        try {
            Process process = Runtime.getRuntime().exec(command);
            BufferedReader reader = new BufferedReader(new InputStreamReader(process.getInputStream()));
            String line;
            while ((line = reader.readLine()) != null)
                output.append(line).append('\n');
            BufferedReader errors = new BufferedReader(new InputStreamReader(process.getErrorStream()));
            while ((line = errors.readLine()) != null)
                output.append(line).append('\n');
            process.waitFor();
        } catch (Throwable t) {
            output.append(t.toString());
        }
        Log.i(TAG, String.join(" ", command) + " -> " + output);
        return output.toString();
    }

    @SuppressLint({"PrivateApi", "DiscouragedPrivateApi", "BlockedPrivateApi"})
    boolean prepareInject() {
        if (m_InjectTried)
            return m_InjectReady;
        m_InjectTried = true;
        try {
            Class<?> global;
            try {
                // Android 14 moved injection into InputManagerGlobal.
                global = Class.forName("android.hardware.input.InputManagerGlobal");
            } catch (ClassNotFoundException e) {
                global = Class.forName("android.hardware.input.InputManager");
            }
            m_InputManager = global.getDeclaredMethod("getInstance").invoke(null);
            m_Inject = global.getMethod("injectInputEvent", InputEvent.class, int.class);
            m_SetDisplayId = InputEvent.class.getMethod("setDisplayId", int.class);
            m_InjectReady = true;
        } catch (Throwable t) {
            Log.w(TAG, "Direct injection unavailable, falling back to the input command", t);
            m_InjectReady = false;
        }
        return m_InjectReady;
    }

    boolean inject(InputEvent event) {
        try {
            m_SetDisplayId.invoke(event, m_DisplayId);
            // INJECT_INPUT_EVENT_MODE_ASYNC
            return (Boolean) m_Inject.invoke(m_InputManager, event, 0);
        } catch (Throwable t) {
            Log.w(TAG, "inject failed", t);
            return false;
        }
    }

    // action: 0 down, 1 up, 2 move (MotionEvent's), in display pixels.
    void touch(int action, float x, float y) {
        if (m_DisplayId < 0)
            return;
        if (!prepareInject()) {
            touchByCommand(action, x, y);
            return;
        }
        long now = SystemClock.uptimeMillis();
        if (action == MotionEvent.ACTION_DOWN) {
            m_DownTime = now;
            m_Down = true;
        } else if (!m_Down) {
            return;
        }
        MotionEvent.PointerProperties[] properties = { new MotionEvent.PointerProperties() };
        properties[0].id = 0;
        properties[0].toolType = MotionEvent.TOOL_TYPE_FINGER;
        MotionEvent.PointerCoords[] coords = { new MotionEvent.PointerCoords() };
        coords[0].x = x;
        coords[0].y = y;
        coords[0].pressure = action == MotionEvent.ACTION_UP ? 0f : 1f;
        coords[0].size = 1f;
        MotionEvent event = MotionEvent.obtain(m_DownTime, now, action, 1, properties, coords, 0, 0, 1f, 1f,
                0, 0, InputDevice.SOURCE_TOUCHSCREEN, 0);
        inject(event);
        event.recycle();
        if (action == MotionEvent.ACTION_UP)
            m_Down = false;
    }

    // Without hidden-API access: a tap, or a swipe from where the touch went down.
    void touchByCommand(int action, float x, float y) {
        String display = String.valueOf(m_DisplayId);
        if (action == MotionEvent.ACTION_DOWN) {
            m_LastX = x;
            m_LastY = y;
            m_DownTime = SystemClock.uptimeMillis();
            m_Down = true;
            return;
        }
        if (action != MotionEvent.ACTION_UP || !m_Down)
            return;
        m_Down = false;
        float dx = x - m_LastX, dy = y - m_LastY;
        if (dx * dx + dy * dy < 400f) {
            run(new String[] { "input", "-d", display, "tap", String.valueOf((int) x), String.valueOf((int) y) });
        } else {
            long duration = Math.max(100, SystemClock.uptimeMillis() - m_DownTime);
            run(new String[] { "input", "-d", display, "swipe", String.valueOf((int) m_LastX), String.valueOf((int) m_LastY),
                    String.valueOf((int) x), String.valueOf((int) y), String.valueOf(duration) });
        }
    }

    void key(int keyCode) {
        if (m_DisplayId < 0)
            return;
        if (!prepareInject()) {
            run(new String[] { "input", "-d", String.valueOf(m_DisplayId), "keyevent", String.valueOf(keyCode) });
            return;
        }
        long now = SystemClock.uptimeMillis();
        for (int action : new int[] { KeyEvent.ACTION_DOWN, KeyEvent.ACTION_UP }) {
            KeyEvent event = new KeyEvent(now, now, action, keyCode, 0, 0, KeyCharacterMap.VIRTUAL_KEYBOARD, 0, 0,
                    InputDevice.SOURCE_KEYBOARD);
            inject(event);
        }
    }

    void release() {
        if (m_Display != null) {
            try {
                m_Display.release();
            } catch (Throwable t) {
                Log.w(TAG, "release failed", t);
            }
        }
        m_Display = null;
        m_DisplayId = -1;
        m_Down = false;
    }
}
