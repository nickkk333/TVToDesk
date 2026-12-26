package com.tvtodesk;

import android.content.Context;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.Paint;
import android.graphics.Path;
import android.graphics.Rect;
import android.os.Build;
import android.util.AttributeSet;
import android.view.MotionEvent;
import android.view.PointerIcon;
import android.view.View;

/**
 * Full-screen transparent overlay that draws the local mouse pointer above the remote
 * video surface at display refresh rate (the MJPEG video only refreshes at 15-24 fps).
 *
 * <p>The arrow is painted directly in {@link #onDraw(Canvas)} at the hotspot coordinates
 * and only the old/new arrow rectangles are invalidated; the view itself is never moved
 * with translation. That keeps the window's content rendering correct on Android TV
 * builds that fail to present translation-only updates of a small overlay view.</p>
 */
public final class CursorView extends View {
    // Classic arrow outline in arbitrary units: tip at (0, 0), tail bottom at (9.7, 20.6).
    private static final float[] ARROW = {
            0f, 0f,
            0f, 17.6f,
            4.2f, 13.5f,
            7.1f, 20.6f,
            9.7f, 19.4f,
            6.7f, 12.4f,
            12.4f, 12.4f,
    };
    private static final float ARROW_W = 12.4f;
    private static final float ARROW_H = 20.6f;
    private static final float ARROW_HEIGHT_DP = 36f;

    private final Paint fillPaint = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint strokePaint = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Path arrowPath = new Path();
    private final Rect tmpRect = new Rect();
    private float scale;
    private float pad;
    private boolean hasHotspot;
    private boolean cursorVisible = true;
    private float hotspotX, hotspotY;

    public CursorView(Context context, AttributeSet attrs) {
        super(context, attrs);
        setFocusable(false);
        setClickable(false);
        setImportantForAccessibility(IMPORTANT_FOR_ACCESSIBILITY_NO);
        if (Build.VERSION.SDK_INT >= 24) {
            // This overlay sits above RemoteView; hide the system pointer here too so the
            // arrow drawn below is the only cursor shown.
            setPointerIcon(PointerIcon.getSystemIcon(context, PointerIcon.TYPE_NULL));
        }
        fillPaint.setStyle(Paint.Style.FILL);
        fillPaint.setColor(Color.WHITE);
        strokePaint.setStyle(Paint.Style.STROKE);
        strokePaint.setColor(Color.BLACK);
        strokePaint.setStrokeJoin(Paint.Join.MITER);
        strokePaint.setStrokeMiter(4f);
    }

    @Override
    protected void onSizeChanged(int w, int h, int oldw, int oldh) {
        super.onSizeChanged(w, h, oldw, oldh);
        float density = getResources().getDisplayMetrics().density;
        float stroke = Math.max(1.5f, 1.15f * density);
        float margin = stroke * 0.5f + 1f;
        pad = margin + 1f;
        scale = Math.max(0.1f, (ARROW_HEIGHT_DP * density) / ARROW_H);
        arrowPath.reset();
        arrowPath.moveTo(ARROW[0] * scale, ARROW[1] * scale);
        for (int i = 2; i < ARROW.length; i += 2) {
            arrowPath.lineTo(ARROW[i] * scale, ARROW[i + 1] * scale);
        }
        arrowPath.close();
        strokePaint.setStrokeWidth(stroke);
    }

    /** Moves the arrow's tip (hotspot) to the given coordinates in this view. */
    public void moveHotspotTo(float x, float y) {
        if (hasHotspot && x == hotspotX && y == hotspotY) return;
        if (hasHotspot) {
            arrowBounds(hotspotX, hotspotY, tmpRect);
            invalidate(tmpRect);
        }
        hotspotX = x;
        hotspotY = y;
        hasHotspot = true;
        arrowBounds(x, y, tmpRect);
        invalidate(tmpRect);
    }

    /** Shows or hides the arrow without changing the overlay visibility (host cursor hidden). */
    public void setCursorVisible(boolean visible) {
        if (cursorVisible == visible) return;
        cursorVisible = visible;
        invalidate();
    }

    private void arrowBounds(float x, float y, Rect out) {
        out.set((int) Math.floor(x - pad), (int) Math.floor(y - pad),
                (int) Math.ceil(x + ARROW_W * scale + pad), (int) Math.ceil(y + ARROW_H * scale + pad));
    }

    @Override
    protected void onDraw(Canvas canvas) {
        super.onDraw(canvas);
        if (!cursorVisible || !hasHotspot || arrowPath.isEmpty()) return;
        int save = canvas.save();
        canvas.translate(hotspotX, hotspotY);
        canvas.drawPath(arrowPath, fillPaint);
        canvas.drawPath(arrowPath, strokePaint);
        canvas.restoreToCount(save);
    }

    @Override
    public boolean onTouchEvent(MotionEvent event) {
        // Never intercept input destined for the remote view underneath.
        return false;
    }
}
