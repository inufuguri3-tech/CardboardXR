package com.cardboardxr.phonescreen;

import android.app.Activity;
import android.content.ComponentName;
import android.content.Intent;
import android.content.ServiceConnection;
import android.content.pm.PackageManager;
import android.content.pm.ResolveInfo;
import android.graphics.PixelFormat;
import android.media.Image;
import android.media.ImageReader;
import android.os.Handler;
import android.os.HandlerThread;
import android.os.IBinder;
import android.os.Parcel;
import android.util.Log;

import java.nio.ByteBuffer;
import java.util.ArrayList;
import java.util.Collections;
import java.util.List;

import rikka.shizuku.Shizuku;

// The app side of the phone screen, called from Unity (PhoneScreenNative.cs) on its main thread.
// It asks Shizuku for permission, starts PhoneScreenService as the shell user, gives it an
// ImageReader's surface to draw a virtual display into, and copies the newest frame into a buffer
// Unity owns, which Unity uploads to a texture. All state is static: there's one screen per app.
public final class PhoneScreenBridge {
    static final String TAG = "PhoneScreenBridge";
    static final int PERMISSION_CODE = 4127;

    static Activity s_Activity;
    static ImageReader s_Reader;
    static HandlerThread s_Thread;
    static IBinder s_Service;
    static ServiceConnection s_Connection;
    static Shizuku.UserServiceArgs s_Args;
    static int s_Width, s_Height, s_Dpi;
    static int s_DisplayId = -1;
    static volatile String s_State = "idle";
    static volatile String s_Error = "";
    static final Object s_Lock = new Object();
    static long s_Frames;

    static final Shizuku.OnRequestPermissionResultListener s_PermissionListener = (requestCode, grantResult) -> {
        if (requestCode != PERMISSION_CODE)
            return;
        Log.i(TAG, "Shizuku permission " + (grantResult == PackageManager.PERMISSION_GRANTED ? "granted" : "denied"));
        if (grantResult == PackageManager.PERMISSION_GRANTED)
            bind();
        else
            setState("denied", "");
    };

    static void setState(String state, String error) {
        s_State = state;
        s_Error = error == null ? "" : error;
        Log.i(TAG, "State " + state + (s_Error.isEmpty() ? "" : ": " + s_Error));
    }

    // idle, no_shizuku, need_permission, denied, binding, ready, error
    public static String state() { return s_State; }

    public static String error() { return s_Error; }

    public static int displayId() { return s_DisplayId; }

    public static boolean shizukuInstalled(Activity activity) {
        try {
            activity.getPackageManager().getPackageInfo("moe.shizuku.privileged.api", 0);
            return true;
        } catch (PackageManager.NameNotFoundException e) {
            return false;
        }
    }

    // Starts everything: asks for Shizuku's permission if needed, then binds the service and makes
    // the display. Safe to call again; it picks up where it stopped.
    public static void start(Activity activity, int width, int height, int dpi) {
        // Shizuku's calls and callbacks expect the UI thread, which isn't Unity's.
        activity.runOnUiThread(() -> {
            try {
                startOnUiThread(activity, width, height, dpi);
            } catch (Throwable t) {
                setState("error", t.toString());
            }
        });
    }

    static void startOnUiThread(Activity activity, int width, int height, int dpi) {
        s_Activity = activity;
        s_Width = width;
        s_Height = height;
        s_Dpi = dpi;
        if (s_Reader == null) {
            s_Thread = new HandlerThread("PhoneScreenFrames");
            s_Thread.start();
            s_Reader = ImageReader.newInstance(width, height, PixelFormat.RGBA_8888, 3);
        }
        if (s_Service != null && s_DisplayId >= 0) {
            setState("ready", "");
            return;
        }
        if (!Shizuku.pingBinder()) {
            setState("no_shizuku", shizukuInstalled(activity)
                    ? "Shizuku is installed but not running. Open Shizuku and start it (wireless debugging)."
                    : "Shizuku is not installed. Install it from the Play Store and start it.");
            return;
        }
        if (Shizuku.isPreV11()) {
            setState("error", "This Shizuku is too old. Update Shizuku.");
            return;
        }
        if (Shizuku.checkSelfPermission() != PackageManager.PERMISSION_GRANTED) {
            Shizuku.removeRequestPermissionResultListener(s_PermissionListener);
            Shizuku.addRequestPermissionResultListener(s_PermissionListener);
            setState("need_permission", "Allow CardboardXR in the Shizuku dialog on the phone's screen.");
            Shizuku.requestPermission(PERMISSION_CODE);
            return;
        }
        bind();
    }

    static void bind() {
        if (s_Connection != null && s_Service == null) {
            setState("binding", "");
            return;
        }
        setState("binding", "");
        s_Args = new Shizuku.UserServiceArgs(new ComponentName(s_Activity.getPackageName(), PhoneScreenService.class.getName()))
                .daemon(false)
                .processNameSuffix("phonescreen")
                .debuggable(false)
                .version(3);
        s_Connection = new ServiceConnection() {
            @Override
            public void onServiceConnected(ComponentName name, IBinder binder) {
                Log.i(TAG, "Service connected");
                s_Service = binder;
                createDisplay();
            }

            @Override
            public void onServiceDisconnected(ComponentName name) {
                Log.w(TAG, "Service disconnected");
                s_Service = null;
                s_DisplayId = -1;
                setState("error", "The screen service stopped. Tap Connect to start it again.");
            }
        };
        try {
            Shizuku.bindUserService(s_Args, s_Connection);
        } catch (Throwable t) {
            s_Connection = null;
            setState("error", "bindUserService: " + t);
        }
    }

    static void createDisplay() {
        Parcel data = Parcel.obtain();
        Parcel reply = Parcel.obtain();
        try {
            data.writeInterfaceToken(PhoneScreenService.DESCRIPTOR);
            s_Reader.getSurface().writeToParcel(data, 0);
            data.writeInt(s_Width);
            data.writeInt(s_Height);
            data.writeInt(s_Dpi);
            s_Service.transact(PhoneScreenService.TX_CREATE, data, reply, 0);
            reply.readException();
            s_DisplayId = reply.readInt();
            String error = reply.readString();
            if (s_DisplayId >= 0)
                setState("ready", "");
            else
                setState("error", "Couldn't make the virtual display: " + error);
        } catch (Throwable t) {
            setState("error", "Display: " + t);
        } finally {
            data.recycle();
            reply.recycle();
        }
    }

    static Parcel call(int code, Parcel data) throws Exception {
        Parcel reply = Parcel.obtain();
        try {
            s_Service.transact(code, data, reply, 0);
            reply.readException();
            return reply;
        } catch (Exception e) {
            reply.recycle();
            throw e;
        } finally {
            data.recycle();
        }
    }

    static Parcel request() {
        Parcel data = Parcel.obtain();
        data.writeInterfaceToken(PhoneScreenService.DESCRIPTOR);
        return data;
    }

    // Starts the app's launcher activity on the virtual display. Returns am's output, or an error.
    public static String launch(String packageName) {
        if (s_Service == null || s_DisplayId < 0)
            return "Not connected";
        Intent intent = s_Activity.getPackageManager().getLaunchIntentForPackage(packageName);
        if (intent == null || intent.getComponent() == null)
            return "No launcher activity for " + packageName;
        try {
            Parcel data = request();
            data.writeString(intent.getComponent().flattenToShortString());
            Parcel reply = call(PhoneScreenService.TX_LAUNCH, data);
            String output = reply.readString();
            reply.recycle();
            return output;
        } catch (Throwable t) {
            return t.toString();
        }
    }

    // action: 0 down, 1 up, 2 move; x and y in display pixels. One-way, so Unity never waits on it.
    public static void touch(int action, float x, float y) {
        if (s_Service == null)
            return;
        Parcel data = request();
        try {
            data.writeInt(action);
            data.writeFloat(x);
            data.writeFloat(y);
            s_Service.transact(PhoneScreenService.TX_TOUCH, data, null, IBinder.FLAG_ONEWAY);
        } catch (Throwable t) {
            Log.w(TAG, "touch", t);
        } finally {
            data.recycle();
        }
    }

    public static void key(int keyCode) {
        if (s_Service == null)
            return;
        Parcel data = request();
        try {
            data.writeInt(keyCode);
            s_Service.transact(PhoneScreenService.TX_KEY, data, null, IBinder.FLAG_ONEWAY);
        } catch (Throwable t) {
            Log.w(TAG, "key", t);
        } finally {
            data.recycle();
        }
    }

    // Copies the newest frame, if there's a new one, into target (a direct buffer of
    // width*height*4 bytes, Unity's), tightly packed RGBA rows, bottom row first so Unity's texture
    // is the right way up. Returns true if it copied.
    public static boolean copyFrame(ByteBuffer target) {
        if (s_Reader == null || target == null)
            return false;
        Image image;
        try {
            image = s_Reader.acquireLatestImage();
        } catch (Throwable t) {
            return false;
        }
        if (image == null)
            return false;
        try {
            Image.Plane plane = image.getPlanes()[0];
            ByteBuffer source = plane.getBuffer();
            int rowStride = plane.getRowStride();
            int rowBytes = s_Width * 4;
            int rows = Math.min(s_Height, image.getHeight());
            if (target.capacity() < rowBytes * s_Height)
                return false;
            for (int y = 0; y < rows; y++) {
                source.limit(y * rowStride + rowBytes);
                source.position(y * rowStride);
                target.limit((s_Height - 1 - y) * rowBytes + rowBytes);
                target.position((s_Height - 1 - y) * rowBytes);
                target.put(source);
            }
            target.clear();
            s_Frames++;
            return true;
        } catch (Throwable t) {
            Log.w(TAG, "copyFrame", t);
            return false;
        } finally {
            image.close();
        }
    }

    // The phone's launchable apps as "label\tpackage" lines, sorted by label.
    public static String listApps(Activity activity) {
        PackageManager manager = activity.getPackageManager();
        Intent intent = new Intent(Intent.ACTION_MAIN).addCategory(Intent.CATEGORY_LAUNCHER);
        List<ResolveInfo> infos = manager.queryIntentActivities(intent, 0);
        List<String> lines = new ArrayList<>();
        String self = activity.getPackageName();
        for (ResolveInfo info : infos) {
            String pkg = info.activityInfo.packageName;
            if (pkg.equals(self) || pkg.equals("moe.shizuku.privileged.api"))
                continue;
            String label = String.valueOf(info.loadLabel(manager)).replace('\t', ' ').replace('\n', ' ');
            String line = label + "\t" + pkg;
            if (!lines.contains(line))
                lines.add(line);
        }
        Collections.sort(lines, String.CASE_INSENSITIVE_ORDER);
        return String.join("\n", lines);
    }

    // Opens Shizuku itself (to start it), or its Play Store page if it isn't installed.
    public static void openShizuku(Activity activity) {
        try {
            Intent intent = activity.getPackageManager().getLaunchIntentForPackage("moe.shizuku.privileged.api");
            if (intent == null)
                intent = new Intent(Intent.ACTION_VIEW, android.net.Uri.parse("market://details?id=moe.shizuku.privileged.api"));
            intent.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK);
            activity.startActivity(intent);
        } catch (Throwable t) {
            Log.w(TAG, "openShizuku", t);
        }
    }

    // Ends the display and the service; the next start makes them again.
    public static void stop(Activity activity) {
        activity.runOnUiThread(PhoneScreenBridge::stopOnUiThread);
    }

    static void stopOnUiThread() {
        if (s_Service != null) {
            try {
                Parcel reply = call(PhoneScreenService.TX_RELEASE, request());
                reply.recycle();
            } catch (Throwable t) {
                Log.w(TAG, "release", t);
            }
        }
        if (s_Args != null) {
            try {
                Shizuku.unbindUserService(s_Args, s_Connection, true);
            } catch (Throwable t) {
                Log.w(TAG, "unbind", t);
            }
        }
        s_Service = null;
        s_Connection = null;
        s_DisplayId = -1;
        if (s_Reader != null) {
            s_Reader.close();
            s_Reader = null;
        }
        if (s_Thread != null) {
            s_Thread.quitSafely();
            s_Thread = null;
        }
        setState("idle", "");
    }
}
