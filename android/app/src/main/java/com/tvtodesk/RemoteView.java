package com.tvtodesk;

import android.content.Context;
import android.graphics.Bitmap;
import android.graphics.BitmapFactory;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.Paint;
import android.graphics.PixelFormat;
import android.graphics.Rect;
import android.os.Build;
import android.util.AttributeSet;
import android.util.Log;
import android.view.MotionEvent;
import android.view.PointerIcon;
import android.view.SurfaceHolder;
import android.view.SurfaceView;

/**
 * SurfaceView that renders the latest JPEG frame it is given, scaled to fit while
 * keeping the desktop aspect ratio (letterboxed on black). A single render thread
 * decodes (reusing the bitmap when possible) and draws; the newest pending frame
 * always replaces any older one that has not been rendered yet.
 */
public final class RemoteView extends SurfaceView implements SurfaceHolder.Callback {
    private static final String TAG = "TVToDesk.RemoteView";

    public interface FrameListener {
        void onFrameRendered();
        void onVideoRectChanged(Rect rect);
    }

    public interface InputListener {
        void onRemoteTouch(MotionEvent e);
        void onRemoteGenericMotion(MotionEvent e);
        void onRemoteCapturedPointer(MotionEvent e);
        void onRemotePointerCaptureChanged(boolean hasCapture);
    }

    private final SurfaceHolder holder;
    private final Paint paint = new Paint(Paint.FILTER_BITMAP_FLAG | Paint.DITHER_FLAG);
    private final Object frameLock = new Object();
    private final Object renderLock = new Object();

    private byte[] pendingJpeg;
    private Bitmap decodeBitmap;
    private Bitmap displayBitmap;
    private boolean hasFrame;
    private volatile boolean running;
    private Thread renderThread;

    private volatile double aspect = 16.0 / 9.0;
    private volatile Rect videoRect = new Rect();
    private int viewW, viewH;
    private FrameListener frameListener;
    private InputListener inputListener;
    private boolean pointerHidden;

    public RemoteView(Context context, AttributeSet attrs) {
        super(context, attrs);
        holder = getHolder();
        holder.addCallback(this);
        setZOrderMediaOverlay(true);
        setWillNotCacheDrawing(false);
        try {
            holder.setFormat(PixelFormat.OPAQUE);
        } catch (Exception ignored) { }
        if (Build.VERSION.SDK_INT >= 24) {
            setPointerIcon(PointerIcon.getSystemIcon(context, PointerIcon.TYPE_NULL));
        }
    }

    public void setFrameListener(FrameListener l) {
        this.frameListener = l;
    }

    public void setInputListener(InputListener l) {
        this.inputListener = l;
    }

    /** Frame width / height of the video. */
    public void setAspect(double aspect) {
        if (aspect > 0.05 && aspect < 20 && Math.abs(aspect - this.aspect) > 0.0005) {
            this.aspect = aspect;
            recomputeVideoRect();
        }
    }

    public Rect getVideoRect() {
        Rect r = videoRect;
        return new Rect(r);
    }

    /** Called from the video thread with a complete JPEG frame. */
    public void submitFrame(byte[] jpeg) {
        if (jpeg == null || jpeg.length == 0) return;
        synchronized (frameLock) {
            pendingJpeg = jpeg;
            hasFrame = true;
            if (running) frameLock.notifyAll();
        }
    }

    public void startRendering() {
        synchronized (renderLock) {
            if (running) return;
            running = true;
            renderThread = new Thread(this::renderLoop, "TVToDesk-Render");
            renderThread.start();
        }
    }

    public void stopRendering() {
        Thread t;
        synchronized (renderLock) {
            if (!running && renderThread == null) return;
            running = false;
            t = renderThread;
            renderThread = null;
        }
        synchronized (frameLock) {
            frameLock.notifyAll();
        }
        if (t != null && t != Thread.currentThread()) {
            try { t.join(700); } catch (InterruptedException ignored) { }
        }
    }

    @Override
    public void surfaceCreated(SurfaceHolder h) {
        startRendering();
    }

    @Override
    public void surfaceChanged(SurfaceHolder h, int format, int width, int height) {
        viewW = width;
        viewH = height;
        recomputeVideoRect();
    }

    @Override
    public void surfaceDestroyed(SurfaceHolder h) {
        stopRendering();
    }

    private void recomputeVideoRect() {
        int w = viewW, h = viewH;
        if (w <= 0 || h <= 0) return;
        double a = aspect;
        int rw, rh;
        if (w / (double) h > a) {
            rh = h;
            rw = (int) Math.round(h * a);
        } else {
            rw = w;
            rh = (int) Math.round(w / a);
        }
        rw = Math.max(2, Math.min(w, rw));
        rh = Math.max(2, Math.min(h, rh));
        int left = (w - rw) / 2;
        int top = (h - rh) / 2;
        Rect r = new Rect(left, top, left + rw, top + rh);
        videoRect = r;
        final FrameListener l = frameListener;
        if (l != null) UiUtils.post(() -> l.onVideoRectChanged(new Rect(r)));
    }

    private void renderLoop() {
        byte[] jpeg = null;
        int consecutiveFailures = 0;
        while (running) {
            synchronized (frameLock) {
                while (running && (!hasFrame || pendingJpeg == null)) {
                    try {
                        frameLock.wait(250);
                    } catch (InterruptedException e) {
                        return;
                    }
                }
                if (!running) break;
                jpeg = pendingJpeg;
                pendingJpeg = null;
                hasFrame = false;
            }
            if (jpeg == null) continue;

            Bitmap bmp = decode(jpeg);
            if (bmp == null) {
                if (++consecutiveFailures <= 3) Log.w(TAG, "failed to decode JPEG frame");
                continue;
            }
            consecutiveFailures = 0;
            displayBitmap = bmp;
            double a = bmp.getWidth() / (double) Math.max(1, bmp.getHeight());
            if (Math.abs(a - aspect) > 0.0005) {
                aspect = a;
                recomputeVideoRect();
            }

            Canvas canvas = null;
            boolean drawn = false;
            try {
                canvas = holder.lockCanvas();
                if (canvas != null) {
                    canvas.drawColor(Color.BLACK);
                    Rect dst = videoRect;
                    canvas.drawBitmap(bmp, null, dst, paint);
                    drawn = true;
                }
            } catch (Exception e) {
                Log.w(TAG, "draw failed: " + e.getMessage());
            } finally {
                if (canvas != null) {
                    try {
                        holder.unlockCanvasAndPost(canvas);
                    } catch (Exception ignored) { }
                }
            }
            if (drawn) {
                final FrameListener l = frameListener;
                if (l != null) UiUtils.MAIN.post(l::onFrameRendered);
            }
        }
    }

    private Bitmap decode(byte[] jpeg) {
        BitmapFactory.Options opts = new BitmapFactory.Options();
        opts.inPreferredConfig = Bitmap.Config.ARGB_8888;
        opts.inMutable = true;
        Bitmap reuse = decodeBitmap;
        if (reuse != null && !reuse.isRecycled()) {
            opts.inBitmap = reuse;
            try {
                Bitmap b = BitmapFactory.decodeByteArray(jpeg, 0, jpeg.length, opts);
                if (b != null) {
                    decodeBitmap = b;
                    displayBitmap = b;
                    return b;
                }
            } catch (RuntimeException e) {
                // Size changed (e.g. quality profile switched to a larger resolution):
                // BitmapFactory cannot reuse the smaller bitmap. Drop it and decode fresh.
            }
            // Never keep the old inBitmap for the fallback decode.
            opts.inBitmap = null;
            decodeBitmap = null;
            displayBitmap = null;
            if (!reuse.isRecycled()) reuse.recycle();
        }
        try {
            Bitmap b = BitmapFactory.decodeByteArray(jpeg, 0, jpeg.length, opts);
            if (b != null) {
                decodeBitmap = b;
                displayBitmap = b;
                return b;
            }
        } catch (OutOfMemoryError oom) {
            decodeBitmap = null;
            displayBitmap = null;
            Log.w(TAG, "out of memory decoding frame");
        } catch (RuntimeException e) {
            decodeBitmap = null;
            displayBitmap = null;
            Log.w(TAG, "decode failed: " + e.getMessage());
        }
        return null;
    }

    private void applyPointerVisibility() {
        if (Build.VERSION.SDK_INT >= 24) {
            try {
                setPointerIcon(pointerHidden
                        ? PointerIcon.getSystemIcon(getContext(), PointerIcon.TYPE_NULL)
                        : PointerIcon.getSystemIcon(getContext(), PointerIcon.TYPE_DEFAULT));
            } catch (Exception ignored) { }
        }
    }

    /** Hides the system pointer (RemoteActivity draws its own pointer overlay instead). */
    public void setSystemPointerHidden(boolean hidden) {
        if (pointerHidden == hidden) return;
        pointerHidden = hidden;
        applyPointerVisibility();
    }

    public void restoreSystemPointer() {
        pointerHidden = false;
        if (Build.VERSION.SDK_INT >= 24) {
            try {
                setPointerIcon(PointerIcon.getSystemIcon(getContext(), PointerIcon.TYPE_DEFAULT));
            } catch (Exception ignored) { }
        }
    }

    // ---- Input forwarding ----

    @Override
    public boolean onTouchEvent(MotionEvent event) {
        InputListener l = inputListener;
        if (l != null) {
            l.onRemoteTouch(event);
            return true;
        }
        return super.onTouchEvent(event);
    }

    @Override
    public boolean onGenericMotionEvent(MotionEvent event) {
        InputListener l = inputListener;
        if (l != null) {
            l.onRemoteGenericMotion(event);
            return true;
        }
        return super.onGenericMotionEvent(event);
    }

    @Override
    public boolean onCapturedPointerEvent(MotionEvent event) {
        InputListener l = inputListener;
        if (l != null) {
            l.onRemoteCapturedPointer(event);
            return true;
        }
        return super.onCapturedPointerEvent(event);
    }

    @Override
    public void onPointerCaptureChange(boolean hasCapture) {
        super.onPointerCaptureChange(hasCapture);
        InputListener l = inputListener;
        if (l != null) l.onRemotePointerCaptureChanged(hasCapture);
    }
}
