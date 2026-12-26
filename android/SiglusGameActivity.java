/* This file adapts the siglus_rs Android player. It is subject to the Mozilla
 * Public License, v. 2.0. See https://mozilla.org/MPL/2.0/. */
package com.chino.siglus;

import android.app.Activity;
import android.app.AlertDialog;
import android.os.Build;
import android.os.Bundle;
import android.os.SystemClock;
import android.util.Log;
import android.view.Choreographer;
import android.view.MotionEvent;
import android.view.SurfaceHolder;
import android.view.SurfaceView;
import android.view.View;
import android.view.WindowInsets;
import android.view.WindowInsetsController;
import android.widget.Toast;

import java.lang.ref.WeakReference;
import java.util.concurrent.ConcurrentHashMap;

public final class SiglusGameActivity extends Activity implements SurfaceHolder.Callback,
        Choreographer.FrameCallback, View.OnTouchListener {
    static final String GAME_ROOT = "game_root";
    private static final String TAG = "RewritePlus";
    private static final int ESCAPE = 0x1b;
    private static final int TOUCH_DOWN = 0;
    private static final int TOUCH_MOVE = 1;
    private static final int TOUCH_UP = 2;
    private static final int TOUCH_CANCEL = 3;
    private static final ConcurrentHashMap<Long, WeakReference<SiglusGameActivity>> ACTIVITIES = new ConcurrentHashMap<>();

    private long engine;
    private long lastFrame;
    private long lastBack;
    private boolean resumed;
    private boolean surfaceReady;
    private boolean framePending;
    private boolean startFailed;
    private boolean multiTouch;
    private String gameRoot;

    @Override protected void onCreate(Bundle state) {
        super.onCreate(state);
        gameRoot = getIntent().getStringExtra(GAME_ROOT);
        if (gameRoot == null) {
            finish();
            return;
        }
        if (Build.VERSION.SDK_INT >= 30) getWindow().setDecorFitsSystemWindows(false);
        SurfaceView screen = new SurfaceView(this);
        screen.setKeepScreenOn(true);
        screen.setOnTouchListener(this);
        screen.getHolder().addCallback(this);
        setContentView(screen);
    }

    @Override protected void onResume() {
        super.onResume();
        resumed = true;
        immersive();
        scheduleFrame();
    }

    @Override protected void onPause() {
        resumed = false;
        stopFrames();
        if (engine != 0) NativeSiglus.touch(engine, TOUCH_CANCEL, 0, 0);
        super.onPause();
    }

    @Override protected void onDestroy() {
        stopFrames();
        if (engine != 0) {
            ACTIVITIES.remove(engine);
            NativeSiglus.destroy(engine);
            engine = 0;
        }
        super.onDestroy();
    }

    @Override public void onWindowFocusChanged(boolean focused) {
        super.onWindowFocusChanged(focused);
        if (focused) immersive();
    }

    @SuppressWarnings("deprecation")
    private void immersive() {
        if (Build.VERSION.SDK_INT >= 30) {
            WindowInsetsController controller = getWindow().getInsetsController();
            if (controller != null) {
                controller.hide(WindowInsets.Type.systemBars());
                controller.setSystemBarsBehavior(WindowInsetsController.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE);
            }
        } else {
            getWindow().getDecorView().setSystemUiVisibility(View.SYSTEM_UI_FLAG_FULLSCREEN
                    | View.SYSTEM_UI_FLAG_HIDE_NAVIGATION | View.SYSTEM_UI_FLAG_IMMERSIVE_STICKY
                    | View.SYSTEM_UI_FLAG_LAYOUT_FULLSCREEN | View.SYSTEM_UI_FLAG_LAYOUT_HIDE_NAVIGATION
                    | View.SYSTEM_UI_FLAG_LAYOUT_STABLE);
        }
    }

    @Override public void surfaceCreated(SurfaceHolder holder) {
        // Wait for surfaceChanged to receive the actual rendering dimensions.
    }

    @Override public void surfaceChanged(SurfaceHolder holder, int format, int width, int height) {
        if (startFailed || width <= 0 || height <= 0) return;
        try {
            if (engine == 0) {
                NativeSiglus.initAndroidContext(getApplicationContext());
                engine = NativeSiglus.create(holder.getSurface(), width, height,
                        getResources().getDisplayMetrics().density, gameRoot);
                if (engine == 0) {
                    showEngineError("siglus_rs could not open this game or initialize the graphics device.");
                    return;
                }
                ACTIVITIES.put(engine, new WeakReference<>(this));
                NativeSiglus.setNativeMessageboxCallback(engine);
                surfaceReady = true;
            } else if (!surfaceReady) {
                surfaceReady = NativeSiglus.setSurface(engine, holder.getSurface(), width, height);
                if (!surfaceReady) {
                    showEngineError("siglus_rs could not restore the rendering surface.");
                    return;
                }
            } else {
                NativeSiglus.resize(engine, width, height);
            }
            scheduleFrame();
        } catch (LinkageError error) {
            Log.e(TAG, "Native player unavailable", error);
            showEngineError("The siglus_rs libraries could not load on this device.");
        }
    }

    @Override public void surfaceDestroyed(SurfaceHolder holder) {
        surfaceReady = false;
        stopFrames();
    }

    private void scheduleFrame() {
        if (resumed && surfaceReady && engine != 0 && !startFailed && !framePending) {
            framePending = true;
            Choreographer.getInstance().postFrameCallback(this);
        }
    }

    private void stopFrames() {
        if (framePending) Choreographer.getInstance().removeFrameCallback(this);
        framePending = false;
        lastFrame = 0;
    }

    @Override public void doFrame(long time) {
        framePending = false;
        if (!resumed || !surfaceReady || engine == 0 || startFailed) return;
        int elapsed = lastFrame == 0 ? 0 : (int) Math.max(0, Math.min(250, (time - lastFrame) / 1_000_000));
        lastFrame = time;
        int status = NativeSiglus.step(engine, elapsed);
        if (status > 0) finish();
        else if (status < 0) showEngineError("siglus_rs encountered an error while running the game. See Android logs for details.");
        else scheduleFrame();
    }

    @Override public boolean onTouch(View view, MotionEvent event) {
        if (engine == 0 || !surfaceReady || startFailed) return false;
        int action = event.getActionMasked();
        if (action == MotionEvent.ACTION_DOWN) {
            multiTouch = false;
            NativeSiglus.touch(engine, TOUCH_DOWN, event.getX(), event.getY());
        } else if (action == MotionEvent.ACTION_POINTER_DOWN && !multiTouch) {
            multiTouch = true;
            NativeSiglus.touch(engine, TOUCH_CANCEL, event.getX(), event.getY());
            escape();
        } else if (!multiTouch) {
            switch (action) {
                case MotionEvent.ACTION_MOVE:
                    NativeSiglus.touch(engine, TOUCH_MOVE, event.getX(), event.getY());
                    break;
                case MotionEvent.ACTION_UP:
                    NativeSiglus.touch(engine, TOUCH_UP, event.getX(), event.getY());
                    view.performClick();
                    break;
                case MotionEvent.ACTION_CANCEL:
                    NativeSiglus.touch(engine, TOUCH_CANCEL, event.getX(), event.getY());
                    break;
                default:
                    break;
            }
        }
        return true;
    }

    @SuppressWarnings("deprecation")
    @Override public void onBackPressed() {
        if (engine == 0 || startFailed) {
            finish();
            return;
        }
        long now = SystemClock.uptimeMillis();
        if (lastBack != 0 && now - lastBack <= 2000) {
            NativeSiglus.saveBeforeExit(engine);
            finish();
            return;
        }
        lastBack = now;
        escape();
        Toast.makeText(this, "Press Back again to exit", Toast.LENGTH_SHORT).show();
    }

    private void escape() {
        NativeSiglus.keyDown(engine, ESCAPE);
        NativeSiglus.keyUp(engine, ESCAPE);
    }

    private void showEngineError(String message) {
        startFailed = true;
        stopFrames();
        new AlertDialog.Builder(this).setTitle("Rewrite+").setMessage(message)
                .setPositiveButton("Close", (dialog, which) -> finish())
                .setOnCancelListener(dialog -> finish()).show();
    }

    public static void onNativeAchievement(long engineHandle, String title, String body) {
        Log.i(TAG, "Achievement: " + title + " — " + body);
    }

    public static void onNativeMessagebox(long handle, long request, int kind, String title, String message) {
        WeakReference<SiglusGameActivity> reference = ACTIVITIES.get(handle);
        SiglusGameActivity activity = reference == null ? null : reference.get();
        if (activity == null) {
            NativeSiglus.submitMessageboxResult(handle, request, cancelValue(kind));
            return;
        }
        activity.runOnUiThread(() -> activity.showGameDialog(handle, request, kind, title, message));
    }

    private static int cancelValue(int kind) {
        if (kind == 3) return 2;
        return kind == 1 || kind == 2 ? 1 : 0;
    }

    private void showGameDialog(long handle, long request, int kind, String title, String message) {
        if (isFinishing() || isDestroyed()) {
            if (engine == handle) NativeSiglus.submitMessageboxResult(handle, request, cancelValue(kind));
            return;
        }
        AlertDialog.Builder dialog = new AlertDialog.Builder(this)
                .setTitle(title == null || title.isEmpty() ? "Rewrite+" : title).setMessage(message)
                .setPositiveButton(kind >= 2 ? "Yes" : "OK",
                        (ignored, which) -> NativeSiglus.submitMessageboxResult(handle, request, 0))
                .setOnCancelListener(ignored -> NativeSiglus.submitMessageboxResult(handle, request, cancelValue(kind)));
        if (kind >= 1) {
            dialog.setNegativeButton(kind == 1 ? "Cancel" : "No",
                    (ignored, which) -> NativeSiglus.submitMessageboxResult(handle, request, 1));
        }
        if (kind == 3) {
            dialog.setNeutralButton("Cancel",
                    (ignored, which) -> NativeSiglus.submitMessageboxResult(handle, request, 2));
        }
        dialog.show();
    }
}
