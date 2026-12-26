package com.tvtodesk;

import android.app.Activity;
import android.app.AlertDialog;
import android.content.Intent;
import android.graphics.Color;
import android.graphics.Rect;
import android.os.Build;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.os.SystemClock;
import android.text.InputType;
import android.util.Log;
import android.view.Gravity;
import android.view.InputDevice;
import android.view.KeyEvent;
import android.view.MotionEvent;
import android.view.View;
import android.view.WindowManager;
import android.widget.Button;
import android.widget.EditText;
import android.widget.FrameLayout;
import android.widget.LinearLayout;
import android.widget.TextView;

/**
 * Full-screen remote desktop session: renders MJPEG video, forwards input to the
 * Windows host and optionally plays back the host's system audio.
 */
public final class RemoteActivity extends Activity implements RemoteView.FrameListener, RemoteView.InputListener {
    private static final String TAG = "TVToDesk.Remote";

    public static final String EXTRA_IP = "ip";
    public static final String EXTRA_CONTROL_PORT = "controlPort";
    public static final String EXTRA_VIDEO_PORT = "videoPort";
    public static final String EXTRA_AUDIO_PORT = "audioPort";
    public static final String EXTRA_HOST_ID = "hostId";
    public static final String EXTRA_NAME = "name";
    public static final String EXTRA_PIN = "pin";
    public static final String EXTRA_PIN_REQUIRED = "pinRequired";
    public static final String EXTRA_AUDIO_AVAILABLE = "audioAvailable";
    public static final String EXTRA_SCREEN_W = "screenW";
    public static final String EXTRA_SCREEN_H = "screenH";

    private static final int VK_ESCAPE = 0x1B;
    private static final long BACK_LONG_PRESS_MS = 450;
    /** Two short Back presses within this window leave the remote session. Matches the hint. */
    private static final long BACK_DOUBLE_MS = 2000;
    private static final long BACK_HINT_MS = 2000;
    private static final int BTN_MASK = MotionEvent.BUTTON_PRIMARY | MotionEvent.BUTTON_SECONDARY
            | MotionEvent.BUTTON_TERTIARY | MotionEvent.BUTTON_BACK | MotionEvent.BUTTON_FORWARD;

    private final Handler main = new Handler(Looper.getMainLooper());
    private Prefs prefs;

    // Session parameters
    private String hostIp;
    private int controlPort, videoPort, audioPort;
    private String hostId, hostName, pin;
    private boolean pinRequired, hostAudioAvailable;
    private int desktopW, desktopH;
    private DeviceInfo device;
    private QualityProfiles quality;

    // UI
    private RemoteView remoteView;
    private CursorView cursorView;
    private LinearLayout toolbar;
    private Button btnControl, btnQuality, btnAudio, btnText, btnMouse, btnHide, btnDisconnect, chipToolbar;
    private TextView statusOverlay, backHint;
    private boolean toolbarVisible = true;

    // Clients
    private ControlClient control;
    private VideoClient videoClient;
    private AudioClient audio;

    // State
    private WelcomeInfo welcome;
    private boolean connecting = true;
    private boolean shutdownDone;
    private boolean audioConnecting, audioActive;
    private boolean backTracking, backLongFired;
    private long lastBackUpElapsed;

    // Pointer capture state
    private boolean capturedMode, capturePending;

    // Local pointer position (normalized desktop coordinates 0..1), drawn by cursorView.
    // It is the single source of truth in both direct and captured modes: the same value
    // positions the local arrow and is sent to the host as an absolute mouse move, so the
    // PC pointer can never drift away from what the user sees.
    private boolean havePointer;
    private double pointerNx = 0.5, pointerNy = 0.5;
    // Time of the last pointer position change driven by this TV's own input. Host cursor
    // reports echoing our own absolute move are ignored for a short window so the local
    // arrow never jumps back to a slightly older position while the TV mouse is moving.
    private long lastLocalPointerElapsed;
    private static final long HOST_CURSOR_ECHO_SUPPRESS_MS = 400;

    // Input accumulators
    private int sentButtonMask;
    private boolean touchDown;
    private float scrollAccumV, scrollAccumH;

    private final Runnable backLongPressRunnable = new Runnable() {
        @Override
        public void run() {
            if (!backTracking) return;
            backLongFired = true;
            lastBackUpElapsed = 0;
            hideBackHint();
            if (!toolbarVisible) {
                exitCaptureIfNeeded();
                showToolbar();
            }
        }
    };

    private final Runnable hideBackHintRunnable = () -> {
        if (backHint != null) backHint.setVisibility(View.GONE);
    };

    private final Runnable captureTimeoutRunnable = () -> {
        if (capturePending && !capturedMode) {
            capturePending = false;
            updateMouseButton();
            syncLocalCursorVisibility();
            UiUtils.toast(this, "无法进入鼠标捕获模式，已保持直接模式");
        }
    };

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        applyImmersive();
        setContentView(R.layout.activity_remote);

        prefs = new Prefs(this);
        Intent it = getIntent();
        hostIp = it.getStringExtra(EXTRA_IP);
        controlPort = it.getIntExtra(EXTRA_CONTROL_PORT, 47821);
        videoPort = it.getIntExtra(EXTRA_VIDEO_PORT, 47822);
        audioPort = it.getIntExtra(EXTRA_AUDIO_PORT, 47823);
        hostId = it.getStringExtra(EXTRA_HOST_ID);
        if (hostId == null) hostId = "manual:" + hostIp;
        hostName = it.getStringExtra(EXTRA_NAME);
        pin = it.getStringExtra(EXTRA_PIN);
        if (pin == null) pin = "";
        pinRequired = it.getBooleanExtra(EXTRA_PIN_REQUIRED, true);
        hostAudioAvailable = it.getBooleanExtra(EXTRA_AUDIO_AVAILABLE, false);
        desktopW = it.getIntExtra(EXTRA_SCREEN_W, 1920);
        desktopH = it.getIntExtra(EXTRA_SCREEN_H, 1080);
        quality = prefs.getQuality();

        device = new DeviceInfo();
        device.ip = hostIp;
        device.controlPort = controlPort;
        device.videoPort = videoPort;
        device.audioPort = audioPort;
        device.id = hostId;
        device.name = hostName == null ? hostIp : hostName;
        device.pinRequired = pinRequired;
        device.audioAvailable = hostAudioAvailable;
        device.screenWidth = desktopW;
        device.screenHeight = desktopH;

        remoteView = findViewById(R.id.remote_view);
        cursorView = findViewById(R.id.local_cursor);
        toolbar = findViewById(R.id.toolbar);
        btnControl = findViewById(R.id.btn_control);
        btnQuality = findViewById(R.id.btn_quality);
        btnAudio = findViewById(R.id.btn_audio);
        btnText = findViewById(R.id.btn_text);
        btnMouse = findViewById(R.id.btn_mouse);
        btnHide = findViewById(R.id.btn_hide);
        btnDisconnect = findViewById(R.id.btn_disconnect);
        chipToolbar = findViewById(R.id.chip_toolbar);
        statusOverlay = findViewById(R.id.status_overlay);
        backHint = findViewById(R.id.back_hint);

        remoteView.setFrameListener(this);
        remoteView.setInputListener(this);
        double aspect = desktopW / (double) Math.max(1, desktopH);
        remoteView.setAspect(aspect > 0.2 ? aspect : 16.0 / 9.0);

        toolbar.setVisibility(View.GONE);
        chipToolbar.setVisibility(View.GONE);
        toolbarVisible = true;

        btnControl.setOnClickListener(v -> hideToolbar());
        btnQuality.setOnClickListener(v -> cycleQuality());
        btnAudio.setOnClickListener(v -> onAudioButtonClicked());
        btnText.setOnClickListener(v -> showTextDialog());
        btnMouse.setOnClickListener(v -> onMouseButtonClicked());
        btnHide.setOnClickListener(v -> hideToolbar());
        btnDisconnect.setOnClickListener(v -> disconnectAndFinish());
        chipToolbar.setOnClickListener(v -> showToolbar());

        updateQualityButton();
        updateMouseButton();
        updateAudioButton();
        showStatus("正在连接电脑…");
        connect();
    }

    private void applyImmersive() {
        getWindow().getDecorView().setSystemUiVisibility(
                View.SYSTEM_UI_FLAG_LAYOUT_STABLE
                        | View.SYSTEM_UI_FLAG_LAYOUT_HIDE_NAVIGATION
                        | View.SYSTEM_UI_FLAG_LAYOUT_FULLSCREEN
                        | View.SYSTEM_UI_FLAG_HIDE_NAVIGATION
                        | View.SYSTEM_UI_FLAG_FULLSCREEN
                        | View.SYSTEM_UI_FLAG_IMMERSIVE_STICKY);
    }

    @Override
    public void onWindowFocusChanged(boolean hasFocus) {
        super.onWindowFocusChanged(hasFocus);
        if (hasFocus) applyImmersive();
    }

    // ------------------------------------------------------------------ connecting

    private void connect() {
        final ControlClient[] holder = new ControlClient[1];
        ControlClient c = new ControlClient(new ControlClient.Callback() {
            @Override
            public void onWelcome(WelcomeInfo w) {
                if (control != holder[0]) return;
                handleWelcome(w);
            }

            @Override
            public void onError(String code, String message) {
                if (control != holder[0]) return;
                handleConnectError(code, message);
            }

            @Override
            public void onClosed(String reason) {
                if (control != holder[0]) return;
                handleControlClosed(reason);
            }

            @Override
            public void onCursor(boolean visible, double nx, double ny) {
                if (control != holder[0]) return;
                handleHostCursor(visible, nx, ny);
            }
        });
        holder[0] = c;
        control = c;
        connecting = true;
        final String deviceName = Build.MODEL == null || Build.MODEL.isEmpty() ? "Android TV" : Build.MODEL;
        final QualityProfiles q = quality;
        final String usePin = pin;
        Thread t = new Thread(() -> c.connectAndHello(device, deviceName, usePin, q), "TVToDesk-Connect");
        t.setDaemon(true);
        t.start();
    }

    private void reconnect() {
        closeVideo();
        stopAudio();
        ControlClient old = control;
        control = null;
        if (old != null) old.close();
        welcome = null;
        connecting = true;
        releaseSentButtons();
        resetMotionAccum();
        toolbar.setVisibility(View.GONE);
        chipToolbar.setVisibility(View.GONE);
        toolbarVisible = true;
        havePointer = false;
        pointerNx = 0.5;
        pointerNy = 0.5;
        lastLocalPointerElapsed = 0;
        if (cursorView != null) cursorView.setCursorVisible(true);
        lastBackUpElapsed = 0;
        hideBackHint();
        syncLocalCursorVisibility();
        remoteView.restoreSystemPointer();
        updateAudioButton();
        showStatus("正在连接电脑…");
        connect();
    }

    private void handleWelcome(WelcomeInfo w) {
        welcome = w;
        connecting = false;
        if (w.name != null && !w.name.isEmpty()) device.name = w.name;
        if (w.id != null && !w.id.isEmpty()) device.id = w.id;
        remoteView.setAspect(w.screenWidth / (double) Math.max(1, w.screenHeight));
        if (!pin.isEmpty()) prefs.setPin(hostId, pin);

        videoClient = new VideoClient(hostIp, w.videoPort, w.session, remoteView::submitFrame, new VideoClient.Listener() {
            @Override
            public void onVideoReconnecting(int attempt) {
                if (remoteView == null || shutdownDone) return;
                showStatus("视频重连中…（第 " + attempt + " 次）");
            }

            @Override
            public void onVideoConnected() {
                if (shutdownDone) return;
                showStatus("已连接，等待画面…");
            }
        });
        videoClient.start();

        // Toolbar becomes available once we are in control.
        toolbar.setVisibility(View.VISIBLE);
        chipToolbar.setVisibility(View.GONE);
        toolbarVisible = true;
        havePointer = false;
        pointerNx = 0.5;
        pointerNy = 0.5;
        lastLocalPointerElapsed = 0;
        if (cursorView != null) cursorView.setCursorVisible(true);
        lastBackUpElapsed = 0;
        hideBackHint();
        syncLocalCursorVisibility();
        remoteView.restoreSystemPointer();
        btnControl.requestFocus();

        if (prefs.isAudioEnabled() && w.audioAvailable) {
            startAudio();
        }
        updateAudioButton();
        updateQualityButton();
        updateMouseButton();
    }

    private void handleConnectError(String code, String message) {
        connecting = false;
        if (shutdownDone || isFinishing()) return;
        if ("BAD_PIN".equals(code)) {
            prefs.setPin(hostId, "");
            showPinErrorDialog(message);
            return;
        }
        String title;
        if ("BUSY".equals(code)) title = "电脑正在被其他设备控制";
        else if ("TOO_MANY_ATTEMPTS".equals(code)) title = "尝试次数过多";
        else title = "连接失败";
        String msg = message == null || message.isEmpty() ? "无法连接到电脑" : message;
        showRetryDialog(title, msg);
    }

    private void showRetryDialog(String title, String message) {
        new AlertDialog.Builder(this)
                .setTitle(title)
                .setMessage(message)
                .setPositiveButton("重试", (d, w) -> reconnect())
                .setNegativeButton("退出", (d, w) -> { shutdown(); finish(); })
                .setOnCancelListener(d -> { shutdown(); finish(); })
                .show();
    }

    private void showPinErrorDialog(String message) {
        EditText input = new EditText(this);
        input.setInputType(InputType.TYPE_CLASS_NUMBER);
        input.setHint("4-8 位数字");
        input.setTextColor(Color.WHITE);
        input.setHintTextColor(0xFF94A3B8);
        input.setGravity(Gravity.CENTER_HORIZONTAL);
        input.setTextSize(26);
        input.setPadding(30, 30, 30, 30);

        FrameLayout box = new FrameLayout(this);
        box.setPadding(40, 20, 40, 0);
        box.addView(input);

        AlertDialog dialog = new AlertDialog.Builder(this)
                .setTitle("配对码错误")
                .setMessage((message == null ? "配对码错误" : message) + "\n请查看电脑端 TVToDesk Host 窗口中显示的配对码。")
                .setView(box)
                .setPositiveButton("重新连接", null)
                .setNegativeButton("退出", (d, w) -> { shutdown(); finish(); })
                .setOnCancelListener(d -> { shutdown(); finish(); })
                .create();
        dialog.setOnShowListener(dlg -> {
            dialog.getButton(AlertDialog.BUTTON_POSITIVE).setOnClickListener(v -> {
                String newPin = input.getText().toString().trim();
                if (newPin.length() < 4 || newPin.length() > 8) {
                    input.setError("请输入 4-8 位数字配对码");
                    return;
                }
                pin = newPin;
                prefs.setPin(hostId, newPin);
                dialog.dismiss();
                reconnect();
            });
            UiUtils.wireDialogEditor(input, dialog, null, null, null);
        });
        dialog.show();
        input.requestFocus();
        if (connecting) showStatus("配对码错误");
    }

    private void handleControlClosed(String reason) {
        if (shutdownDone) return;
        UiUtils.toastLong(this, reason == null || reason.isEmpty() ? "与电脑的连接已断开" : reason);
        shutdown();
        finish();
    }

    // ------------------------------------------------------------------ lifecycle

    @Override
    protected void onStop() {
        super.onStop();
        if (!isChangingConfigurations()) {
            shutdown();
            finish();
        }
    }

    @Override
    protected void onDestroy() {
        shutdown();
        super.onDestroy();
    }

    /** Idempotent teardown of every network client and renderer. */
    private void shutdown() {
        if (shutdownDone) return;
        shutdownDone = true;
        connecting = false;
        capturePending = false;
        capturedMode = false;
        lastBackUpElapsed = 0;
        main.removeCallbacks(backLongPressRunnable);
        main.removeCallbacks(captureTimeoutRunnable);
        main.removeCallbacks(hideBackHintRunnable);
        if (backHint != null) backHint.setVisibility(View.GONE);
        syncLocalCursorVisibility();
        ControlClient ctl = control;
        if (ctl != null) {
            releaseSentButtons();
            ctl.close();
        }
        control = null;
        closeVideo();
        stopAudio();
        if (remoteView != null) {
            remoteView.stopRendering();
            remoteView.restoreSystemPointer();
        }
    }

    private void closeVideo() {
        VideoClient v = videoClient;
        videoClient = null;
        if (v != null) v.close();
    }

    private void disconnectAndFinish() {
        shutdown();
        finish();
    }

    // ------------------------------------------------------------------ status overlay

    private void showStatus(String text) {
        if (statusOverlay == null) return;
        statusOverlay.setText(text);
        statusOverlay.setVisibility(View.VISIBLE);
    }

    private void hideStatus() {
        if (statusOverlay == null) return;
        statusOverlay.setVisibility(View.GONE);
    }

    // ------------------------------------------------------------------ toolbar

    private void showToolbar() {
        if (welcome == null) return;
        exitCaptureIfNeeded();
        releaseSentButtons();
        toolbar.setVisibility(View.VISIBLE);
        chipToolbar.setVisibility(View.GONE);
        toolbarVisible = true;
        lastBackUpElapsed = 0;
        hideBackHint();
        syncLocalCursorVisibility();
        remoteView.restoreSystemPointer();
        updateQualityButton();
        updateAudioButton();
        updateMouseButton();
        btnControl.requestFocus();
    }

    private void hideToolbar() {
        exitCaptureIfNeeded();
        releaseSentButtons();
        toolbar.setVisibility(View.GONE);
        toolbarVisible = false;
        chipToolbar.setVisibility(welcome != null && !shutdownDone ? View.VISIBLE : View.GONE);
        remoteView.requestFocus();
        remoteView.setSystemPointerHidden(true);
        syncLocalCursorVisibility();
    }

    private void updateQualityButton() {
        if (btnQuality != null) btnQuality.setText("画质: " + quality.label);
    }

    private void cycleQuality() {
        QualityProfiles[] all = QualityProfiles.values();
        quality = all[(quality.ordinal() + 1) % all.length];
        prefs.setQuality(quality);
        updateQualityButton();
        if (control != null && welcome != null) control.sendConfig(quality);
        UiUtils.toast(this, "画质已切换为 " + quality.label + "（" + quality.width + "×" + quality.height + "）");
    }

    private void updateMouseButton() {
        if (btnMouse == null) return;
        if (capturePending) btnMouse.setText("鼠标: 捕获中…");
        else if (capturedMode) btnMouse.setText("鼠标: 捕获");
        else btnMouse.setText("鼠标: 直接");
    }

    private void onMouseButtonClicked() {
        if (welcome == null) return;
        if (capturedMode || capturePending) {
            exitCaptureIfNeeded();
            showToolbar();
            return;
        }
        if (Build.VERSION.SDK_INT < 26) {
            UiUtils.toast(this, "当前系统版本不支持鼠标捕获模式（需要 Android 8.0 及以上）");
            return;
        }
        // Hide the toolbar and ask the remote view to capture the pointer.
        releaseSentButtons();
        toolbar.setVisibility(View.GONE);
        chipToolbar.setVisibility(View.GONE);
        toolbarVisible = false;
        capturePending = true;
        updateMouseButton();
        syncLocalCursorVisibility();
        remoteView.requestFocus();
        remoteView.post(() -> {
            if (capturePending && !shutdownDone) {
                try {
                    remoteView.requestPointerCapture();
                    main.removeCallbacks(captureTimeoutRunnable);
                    main.postDelayed(captureTimeoutRunnable, 900);
                } catch (Exception e) {
                    capturePending = false;
                    updateMouseButton();
                    showToolbar();
                    UiUtils.toast(this, "无法进入鼠标捕获模式");
                }
            }
        });
    }

    private void exitCaptureIfNeeded() {
        boolean wasActive = capturedMode || capturePending;
        if (!wasActive) return;
        capturePending = false;
        boolean wasCaptured = capturedMode;
        capturedMode = false;
        main.removeCallbacks(captureTimeoutRunnable);
        releaseSentButtons();
        resetMotionAccum();
        if (wasCaptured && Build.VERSION.SDK_INT >= 26) {
            try { remoteView.releasePointerCapture(); } catch (Exception ignored) { }
        }
        updateMouseButton();
        syncLocalCursorVisibility();
    }

    private void updateAudioButton() {
        if (btnAudio == null) return;
        if (welcome == null) {
            btnAudio.setText(audioConnecting ? "声音: 连接中…" : "声音: …");
            return;
        }
        if (audioConnecting) btnAudio.setText("声音: 连接中…");
        else if (audioActive) btnAudio.setText("声音: 开");
        else if (!welcome.audioAvailable) btnAudio.setText("声音: 不可用");
        else btnAudio.setText("声音: 关");
    }

    private void onAudioButtonClicked() {
        if (welcome == null) return;
        if (audioActive || audioConnecting) {
            prefs.setAudioEnabled(false);
            stopAudio();
            updateAudioButton();
        } else if (!welcome.audioAvailable) {
            UiUtils.toast(this, "电脑端没有可用的音频输出设备，或已关闭声音采集");
            updateAudioButton();
        } else {
            prefs.setAudioEnabled(true);
            startAudio();
            updateAudioButton();
        }
    }

    private void startAudio() {
        if (welcome == null || audio != null) return;
        audioConnecting = true;
        audioActive = false;
        final AudioClient[] holder = new AudioClient[1];
        AudioClient c = new AudioClient(this, hostIp, welcome.audioPort, welcome.session,
                welcome.audioSampleRate, welcome.audioChannels, new AudioClient.Listener() {
            @Override
            public void onAudioStarted() {
                if (audio != holder[0]) return;
                audioConnecting = false;
                audioActive = true;
                updateAudioButton();
            }

            @Override
            public void onAudioError(String message) {
                if (audio != holder[0]) return;
                UiUtils.toast(RemoteActivity.this, "声音播放失败: " + message);
            }

            @Override
            public void onAudioStopped() {
                if (audio != holder[0]) return;
                audio = null;
                audioConnecting = false;
                audioActive = false;
                updateAudioButton();
            }
        });
        holder[0] = c;
        audio = c;
        c.start();
    }

    private void stopAudio() {
        AudioClient c = audio;
        audio = null;
        audioConnecting = false;
        audioActive = false;
        if (c != null) c.stop();
    }

    private void showTextDialog() {
        if (welcome == null) return;
        EditText input = new EditText(this);
        input.setSingleLine(true);
        input.setHint("输入要发送到电脑的文字（支持中文）");
        input.setTextColor(Color.WHITE);
        input.setHintTextColor(0xFF94A3B8);
        input.setTextSize(20);
        input.setPadding(36, 30, 36, 30);

        FrameLayout box = new FrameLayout(this);
        box.setPadding(36, 20, 36, 0);
        box.addView(input);

        AlertDialog dialog = new AlertDialog.Builder(this)
                .setTitle("发送文本到电脑")
                .setView(box)
                .setPositiveButton("发送", null)
                .setNegativeButton("取消", null)
                .create();
        dialog.setOnShowListener(dlg -> {
            dialog.getButton(AlertDialog.BUTTON_POSITIVE).setOnClickListener(v -> {
                String text = input.getText().toString();
                if (!text.isEmpty() && control != null) control.sendText(text);
                dialog.dismiss();
            });
            UiUtils.wireDialogEditor(input, dialog, null, null, null);
        });
        dialog.show();
        input.requestFocus();
    }

    // ------------------------------------------------------------------ keys

    @Override
    public boolean dispatchKeyEvent(KeyEvent event) {
        int keyCode = event.getKeyCode();
        int action = event.getAction();

        // While connecting (or after teardown) let the system handle keys (Back exits).
        if (welcome == null || shutdownDone) {
            return super.dispatchKeyEvent(event);
        }

        // Many Android TV firmwares synthesize KEYCODE_BACK for the USB mouse secondary
        // button instead of delivering an ACTION_BUTTON_PRESS motion event, so the right
        // click would otherwise be handled as the TV Back key (sending Esc / exiting).
        if (keyCode == KeyEvent.KEYCODE_BACK && isMouseBack(event)) {
            return handleMouseBackKey(event, action);
        }

        if (keyCode == KeyEvent.KEYCODE_BACK) {
            if (action == KeyEvent.ACTION_DOWN) {
                if (event.getRepeatCount() == 0) {
                    backTracking = true;
                    backLongFired = false;
                    main.removeCallbacks(backLongPressRunnable);
                    main.postDelayed(backLongPressRunnable, BACK_LONG_PRESS_MS);
                }
                return true;
            }
            if (action == KeyEvent.ACTION_UP) {
                main.removeCallbacks(backLongPressRunnable);
                long now = SystemClock.uptimeMillis();
                if (backTracking && !backLongFired) {
                    if (lastBackUpElapsed != 0 && now - lastBackUpElapsed <= BACK_DOUBLE_MS) {
                        // Second short press: leave the remote session instead of sending
                        // another Escape. Works from both toolbar and control state.
                        backTracking = false;
                        backLongFired = false;
                        lastBackUpElapsed = 0;
                        hideBackHint();
                        UiUtils.toast(this, "已退出远程控制");
                        disconnectAndFinish();
                        return true;
                    }
                    if (toolbarVisible) {
                        hideToolbar();
                    } else if (control != null) {
                        // Short press while in control: send Escape to the PC. A second press
                        // within the window leaves the session instead of sending another one.
                        control.sendKey(VK_ESCAPE, true);
                        control.sendKey(VK_ESCAPE, false);
                    }
                    showBackHint();
                    lastBackUpElapsed = now;
                } else {
                    // Long press already fired: don't let the release pair with a later press.
                    lastBackUpElapsed = 0;
                }
                backTracking = false;
                backLongFired = false;
                return true;
            }
            return true;
        }

        // Any other key breaks a pending Back double-press window.
        if (action == KeyEvent.ACTION_DOWN) lastBackUpElapsed = 0;

        if (keyCode == KeyEvent.KEYCODE_MENU) {
            if (action == KeyEvent.ACTION_DOWN && event.getRepeatCount() == 0) {
                if (toolbarVisible) {
                    exitCaptureIfNeeded();
                    hideToolbar();
                } else {
                    showToolbar();
                }
            }
            return true;
        }

        if (toolbarVisible) {
            return super.dispatchKeyEvent(event);
        }

        int vk = KeyMap.toWindowsVk(keyCode);
        if (vk == 0) {
            // Volume keys and anything unmapped stay with Android.
            return super.dispatchKeyEvent(event);
        }
        if (action == KeyEvent.ACTION_DOWN) {
            if (control != null) control.sendKey(vk, true);
            return true;
        }
        if (action == KeyEvent.ACTION_UP) {
            if (control != null) control.sendKey(vk, false);
            return true;
        }
        if (action == KeyEvent.ACTION_MULTIPLE) {
            return true;
        }
        return super.dispatchKeyEvent(event);
    }

    /** True when a BACK key event comes from a mouse / pointing device (not the remote or a keyboard). */
    private static boolean isMouseBack(KeyEvent event) {
        if (event.isFromSource(InputDevice.SOURCE_MOUSE)) return true;
        InputDevice device = event.getDevice();
        return device != null && (device.getSources() & InputDevice.SOURCE_MOUSE) == InputDevice.SOURCE_MOUSE;
    }

    /**
     * Treats a mouse-synthesized BACK key as the USB mouse secondary (right) button:
     * hides the toolbar when it is shown, otherwise forwards a right click to the PC.
     * It never arms the Back double-press exit.
     */
    private boolean handleMouseBackKey(KeyEvent event, int action) {
        if (action == KeyEvent.ACTION_DOWN) {
            lastBackUpElapsed = 0;
            if (event.getRepeatCount() != 0) return true;
            if (toolbarVisible) {
                hideToolbar();
            } else {
                applyButtonMask(sentButtonMask | MotionEvent.BUTTON_SECONDARY);
            }
            return true;
        }
        if (action == KeyEvent.ACTION_UP) {
            applyButtonMask(sentButtonMask & ~MotionEvent.BUTTON_SECONDARY);
            return true;
        }
        return true;
    }

    // ------------------------------------------------------------------ RemoteView callbacks

    @Override
    public void onFrameRendered() {
        if (statusOverlay != null && statusOverlay.getVisibility() == View.VISIBLE) hideStatus();
    }

    @Override
    public void onVideoRectChanged(Rect rect) {
        // Keep the locally drawn pointer aligned with the letterboxed video rect.
        updateLocalCursorPosition();
    }

    @Override
    public void onRemoteTouch(MotionEvent e) {
        handleDirect(e);
    }

    @Override
    public void onRemoteGenericMotion(MotionEvent e) {
        handleDirect(e);
    }

    @Override
    public void onRemoteCapturedPointer(MotionEvent e) {
        handleCaptured(e);
    }

    @Override
    public void onRemotePointerCaptureChanged(boolean hasCapture) {
        if (hasCapture) {
            if (capturePending || capturedMode) {
                capturePending = false;
                capturedMode = true;
                main.removeCallbacks(captureTimeoutRunnable);
                releaseSentButtons();
                resetMotionAccum();
                if (!havePointer) {
                    // No direct-mode position yet: start from the middle of the desktop
                    // and move the PC pointer there so both sides agree.
                    pointerNx = 0.5;
                    pointerNy = 0.5;
                    havePointer = true;
                    if (control != null) control.sendMouseMove(pointerNx, pointerNy);
                }
                remoteView.setSystemPointerHidden(true);
                updateMouseButton();
                updateLocalCursorPosition();
                syncLocalCursorVisibility();
            } else if (Build.VERSION.SDK_INT >= 26) {
                // Unexpected capture: release it again.
                try { remoteView.releasePointerCapture(); } catch (Exception ignored) { }
            }
        } else {
            if (capturedMode || capturePending) {
                capturePending = false;
                capturedMode = false;
                main.removeCallbacks(captureTimeoutRunnable);
                releaseSentButtons();
                resetMotionAccum();
                updateMouseButton();
                if (!toolbarVisible) showToolbar();
            }
        }
    }

    // ------------------------------------------------------------------ direct mouse / touch

    private void handleDirect(MotionEvent e) {
        if (toolbarVisible || control == null || welcome == null || shutdownDone) return;
        int action = e.getActionMasked();
        boolean mouse = (e.getSource() & InputDevice.SOURCE_MOUSE) == InputDevice.SOURCE_MOUSE;
        if (!mouse) {
            handleTouch(e, action);
            return;
        }
        switch (action) {
            case MotionEvent.ACTION_SCROLL:
                handleScroll(e);
                break;
            case MotionEvent.ACTION_HOVER_ENTER:
            case MotionEvent.ACTION_HOVER_EXIT:
                break;
            case MotionEvent.ACTION_CANCEL:
                releaseSentButtons();
                break;
            case MotionEvent.ACTION_DOWN:
            case MotionEvent.ACTION_UP:
            case MotionEvent.ACTION_MOVE:
            case MotionEvent.ACTION_HOVER_MOVE:
            case MotionEvent.ACTION_BUTTON_PRESS:
            case MotionEvent.ACTION_BUTTON_RELEASE:
                // Position the pointer before processing the button state change so a
                // click always lands where the local cursor is, not at the previous spot.
                float x = e.getX(), y = e.getY();
                if (isInsideVideo(x, y)) setPointerFromView(x, y);
                syncButtons(e.getButtonState());
                break;
            default:
                break;
        }
    }

    private void handleTouch(MotionEvent e, int action) {
        switch (action) {
            case MotionEvent.ACTION_DOWN:
                if (!touchDown && isInsideVideo(e.getX(), e.getY())) {
                    touchDown = true;
                    setPointerFromView(e.getX(), e.getY());
                    sentButtonMask |= MotionEvent.BUTTON_PRIMARY;
                    sendButton("left", true);
                }
                break;
            case MotionEvent.ACTION_MOVE:
                if (touchDown && isInsideVideo(e.getX(), e.getY())) {
                    setPointerFromView(e.getX(), e.getY());
                }
                break;
            case MotionEvent.ACTION_UP:
            case MotionEvent.ACTION_CANCEL:
                if (touchDown) {
                    touchDown = false;
                    sentButtonMask &= ~MotionEvent.BUTTON_PRIMARY;
                    sendButton("left", false);
                }
                break;
            default:
                break;
        }
    }

    // ------------------------------------------------------------------ captured pointer (relative)

    private void handleCaptured(MotionEvent e) {
        if (control == null || welcome == null || shutdownDone) return;
        int action = e.getActionMasked();
        if (action == MotionEvent.ACTION_SCROLL) {
            handleScroll(e);
            return;
        }
        if (action == MotionEvent.ACTION_CANCEL) {
            releaseSentButtons();
            return;
        }
        // In pointer capture Android switches the mouse to SOURCE_MOUSE_RELATIVE: every
        // sample carries its own delta in X/Y, and a batched event keeps the older samples
        // in getHistoricalX/Y. Summing history + current keeps fast mouse movement exact
        // instead of dropping samples. The main event of a sample is MOVE (or DOWN/UP when
        // the primary button changes) and carries the delta; the BUTTON_PRESS/BUTTON_RELEASE/
        // SCROLL events synthesized for the same sample repeat that delta, so they must not
        // be counted again (which used to double the movement whenever a button was used).
        if (action == MotionEvent.ACTION_MOVE || action == MotionEvent.ACTION_DOWN
                || action == MotionEvent.ACTION_UP) {
            float dx = 0f, dy = 0f;
            int history = e.getHistorySize();
            for (int h = 0; h < history; h++) {
                dx += e.getHistoricalX(h);
                dy += e.getHistoricalY(h);
            }
            dx += e.getX();
            dy += e.getY();
            if (Float.isFinite(dx) && Float.isFinite(dy) && (dx != 0f || dy != 0f)) {
                Rect r = remoteView.getVideoRect();
                if (r.width() > 0 && r.height() > 0) {
                    // Relative deltas are converted to a new absolute position locally.
                    // The same normalized position drives the local arrow and the PC
                    // pointer, so Windows pointer acceleration cannot desynchronize them.
                    double nx = clamp01(pointerNx + dx / r.width());
                    double ny = clamp01(pointerNy + dy / r.height());
                    if (!havePointer || nx != pointerNx || ny != pointerNy) {
                        pointerNx = nx;
                        pointerNy = ny;
                        havePointer = true;
                        lastLocalPointerElapsed = SystemClock.elapsedRealtime();
                        if (control != null) control.sendMouseMove(pointerNx, pointerNy);
                        updateLocalCursorPosition();
                        syncLocalCursorVisibility();
                    }
                }
            }
        }
        syncButtons(e.getButtonState());
    }

    // ------------------------------------------------------------------ shared input helpers

    private boolean isInsideVideo(float x, float y) {
        Rect r = remoteView.getVideoRect();
        return r.width() > 0 && r.height() > 0 && x >= r.left && x < r.right && y >= r.top && y < r.bottom;
    }

    private static double clamp01(double v) {
        if (!(v >= 0.0)) return 0.0; // also normalizes NaN
        return Math.min(1.0, v);
    }

    /**
     * Maps view coordinates inside the video to a normalized desktop position, sends it
     * to the host and moves the local cursor there. Returns false when outside the video.
     */
    private boolean setPointerFromView(float x, float y) {
        Rect r = remoteView.getVideoRect();
        if (r.width() <= 0 || r.height() <= 0) return false;
        if (x < r.left || x >= r.right || y < r.top || y >= r.bottom) return false;
        double nx = clamp01((x - r.left) / (double) r.width());
        double ny = clamp01((y - r.top) / (double) r.height());
        boolean moved = !havePointer || nx != pointerNx || ny != pointerNy;
        pointerNx = nx;
        pointerNy = ny;
        havePointer = true;
        lastLocalPointerElapsed = SystemClock.elapsedRealtime();
        if (moved && control != null) control.sendMouseMove(pointerNx, pointerNy);
        updateLocalCursorPosition();
        syncLocalCursorVisibility();
        return true;
    }

    // ------------------------------------------------------------------ local cursor / back hint

    /** Shows the locally drawn pointer while in control (toolbar hidden) and hides it otherwise. */
    private void syncLocalCursorVisibility() {
        if (cursorView == null) return;
        boolean show = !toolbarVisible && !shutdownDone && welcome != null
                && havePointer && !capturePending;
        int want = show ? View.VISIBLE : View.GONE;
        if (cursorView.getVisibility() != want) cursorView.setVisibility(want);
        if (show) updateLocalCursorPosition();
    }

    private void updateLocalCursorPosition() {
        if (cursorView == null || !havePointer) return;
        Rect r = remoteView.getVideoRect();
        if (r.width() <= 0 || r.height() <= 0) return;
        float x = r.left + (float) (pointerNx * r.width());
        float y = r.top + (float) (pointerNy * r.height());
        cursorView.moveHotspotTo(x, y);
    }

    private void showBackHint() {
        if (backHint == null) return;
        backHint.setText("再按一次返回键退出远程控制");
        backHint.setVisibility(View.VISIBLE);
        main.removeCallbacks(hideBackHintRunnable);
        main.postDelayed(hideBackHintRunnable, BACK_HINT_MS);
    }

    private void hideBackHint() {
        main.removeCallbacks(hideBackHintRunnable);
        if (backHint != null && backHint.getVisibility() != View.GONE) backHint.setVisibility(View.GONE);
    }

    private void sendButton(String name, boolean down) {
        if (control != null) control.sendMouseButton(name, down);
    }

    // ------------------------------------------------------------------ host cursor sync

    /**
     * Mirrors the PC's real cursor on the TV. In local-cursor mode the host does not bake the
     * cursor into the video, so it streams its cursor position over the control channel;
     * this makes a USB mouse connected to the PC show up on the TV in sync.
     */
    private void handleHostCursor(boolean visible, double nx, double ny) {
        if (welcome == null || shutdownDone) return;
        if (cursorView != null) cursorView.setCursorVisible(visible);
        if (SystemClock.elapsedRealtime() - lastLocalPointerElapsed < HOST_CURSOR_ECHO_SUPPRESS_MS) {
            // Echo of a move this TV just sent: pointerNx/Ny is already newer.
            return;
        }
        pointerNx = clamp01(nx);
        pointerNy = clamp01(ny);
        havePointer = true;
        updateLocalCursorPosition();
        syncLocalCursorVisibility();
    }

    /** Compares the event's pressed buttons with what the PC currently believes and sends transitions. */
    private void syncButtons(int buttonState) {
        applyButtonMask(buttonState);
    }

    /** Compares the desired button mask with what the PC currently believes and sends transitions. */
    private void applyButtonMask(int buttonState) {
        int mask = buttonState & BTN_MASK;
        int changed = mask ^ sentButtonMask;
        if (changed == 0) return;
        if ((changed & MotionEvent.BUTTON_PRIMARY) != 0) sendButton("left", (mask & MotionEvent.BUTTON_PRIMARY) != 0);
        if ((changed & MotionEvent.BUTTON_SECONDARY) != 0) sendButton("right", (mask & MotionEvent.BUTTON_SECONDARY) != 0);
        if ((changed & MotionEvent.BUTTON_TERTIARY) != 0) sendButton("middle", (mask & MotionEvent.BUTTON_TERTIARY) != 0);
        if ((changed & MotionEvent.BUTTON_BACK) != 0) sendButton("x1", (mask & MotionEvent.BUTTON_BACK) != 0);
        if ((changed & MotionEvent.BUTTON_FORWARD) != 0) sendButton("x2", (mask & MotionEvent.BUTTON_FORWARD) != 0);
        sentButtonMask = mask;
    }

    /** Releases every mouse button the PC currently believes is held. */
    private void releaseSentButtons() {
        int mask = sentButtonMask;
        sentButtonMask = 0;
        touchDown = false;
        if (mask == 0 || control == null) return;
        if ((mask & MotionEvent.BUTTON_PRIMARY) != 0) control.sendMouseButton("left", false);
        if ((mask & MotionEvent.BUTTON_SECONDARY) != 0) control.sendMouseButton("right", false);
        if ((mask & MotionEvent.BUTTON_TERTIARY) != 0) control.sendMouseButton("middle", false);
        if ((mask & MotionEvent.BUTTON_BACK) != 0) control.sendMouseButton("x1", false);
        if ((mask & MotionEvent.BUTTON_FORWARD) != 0) control.sendMouseButton("x2", false);
    }

    private void resetMotionAccum() {
        scrollAccumV = 0;
        scrollAccumH = 0;
    }

    private void handleScroll(MotionEvent e) {
        if (control == null) return;
        float v = e.getAxisValue(MotionEvent.AXIS_VSCROLL);
        if (Float.isFinite(v) && v != 0f) {
            scrollAccumV += v;
            int notches = (int) scrollAccumV;
            if (notches != 0) {
                scrollAccumV -= notches;
                control.sendWheel(notches * 120, false);
            }
        }
        float h = e.getAxisValue(MotionEvent.AXIS_HSCROLL);
        if (Float.isFinite(h) && h != 0f) {
            scrollAccumH += h;
            int notches = (int) scrollAccumH;
            if (notches != 0) {
                scrollAccumH -= notches;
                control.sendWheel(notches * 120, true);
            }
        }
    }
}
