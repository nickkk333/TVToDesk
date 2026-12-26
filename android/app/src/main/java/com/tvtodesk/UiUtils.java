package com.tvtodesk;

import android.app.AlertDialog;
import android.content.Context;
import android.os.Handler;
import android.os.Looper;
import android.view.KeyEvent;
import android.view.View;
import android.view.inputmethod.EditorInfo;
import android.widget.Button;
import android.widget.EditText;
import android.widget.Toast;

/** Small main-thread helpers. */
public final class UiUtils {
    private UiUtils() {}

    public static final Handler MAIN = new Handler(Looper.getMainLooper());

    public static void post(Runnable r) {
        if (Looper.myLooper() == Looper.getMainLooper()) r.run();
        else MAIN.post(r);
    }

    public static void toast(Context ctx, String msg) {
        if (ctx == null) return;
        Toast.makeText(ctx.getApplicationContext(), msg, Toast.LENGTH_SHORT).show();
    }

    public static void toastLong(Context ctx, String msg) {
        if (ctx == null) return;
        Toast.makeText(ctx.getApplicationContext(), msg, Toast.LENGTH_LONG).show();
    }

    /**
     * Makes an AlertDialog's EditText usable with a TV remote: D-pad down (or forward)
     * moves focus from the editor to the next field / positive button, D-pad up moves
     * to the previous field, and the IME "Done" action (or hardware Enter) clicks the
     * positive button.
     *
     * <p>EditText swallows D-pad arrow keys to move its cursor, so focus never leaves
     * the field on its own; an OnKeyListener intercepts up/down before that happens.</p>
     *
     * @param nextDown optional view to focus on D-pad down (e.g. the next EditText);
     *                 when null the dialog's positive button is used.
     * @param prevUp   optional view to focus on D-pad up (e.g. the previous EditText);
     *                 when null the default focus search applies.
     * @param onSubmit optional action invoked from the IME action; may be null when the
     *                 positive button's click listener is already set.
     */
    public static void wireDialogEditor(EditText input, AlertDialog dialog, View nextDown,
                                        View prevUp, Runnable onSubmit) {
        input.setSingleLine(true);
        input.setImeOptions(EditorInfo.IME_ACTION_DONE);
        input.setOnEditorActionListener((v, actionId, event) -> {
            if (actionId == EditorInfo.IME_ACTION_DONE || actionId == EditorInfo.IME_ACTION_GO
                    || actionId == EditorInfo.IME_ACTION_NEXT || actionId == EditorInfo.IME_ACTION_SEND) {
                submitDialog(dialog, onSubmit);
                return true;
            }
            return false;
        });
        input.setOnKeyListener((v, keyCode, event) -> {
            if (keyCode == KeyEvent.KEYCODE_ENTER) {
                if (event.getAction() == KeyEvent.ACTION_DOWN) submitDialog(dialog, onSubmit);
                return true;
            }
            if (event.getAction() != KeyEvent.ACTION_DOWN) return false;
            if (keyCode == KeyEvent.KEYCODE_DPAD_DOWN) {
                View target = nextDown != null ? nextDown : dialog.getButton(AlertDialog.BUTTON_POSITIVE);
                return target != null && target.requestFocus();
            }
            if (keyCode == KeyEvent.KEYCODE_DPAD_UP && prevUp != null) {
                return prevUp.requestFocus();
            }
            return false;
        });
        Button positive = dialog.getButton(AlertDialog.BUTTON_POSITIVE);
        View down = nextDown != null ? nextDown : positive;
        if (down != null) {
            if (down.getId() == View.NO_ID) down.setId(View.generateViewId());
            input.setNextFocusDownId(down.getId());
            input.setNextFocusForwardId(down.getId());
        }
        if (prevUp != null) {
            if (prevUp.getId() == View.NO_ID) prevUp.setId(View.generateViewId());
            input.setNextFocusUpId(prevUp.getId());
        }
    }

    private static void submitDialog(AlertDialog dialog, Runnable onSubmit) {
        if (!dialog.isShowing()) return;
        if (onSubmit != null) {
            onSubmit.run();
        } else {
            Button positive = dialog.getButton(AlertDialog.BUTTON_POSITIVE);
            if (positive != null) positive.performClick();
        }
    }

    public static void closeQuietly(java.io.Closeable c) {
        if (c == null) return;
        try { c.close(); } catch (Exception ignored) { }
    }

    public static void closeQuietly(java.net.Socket s) {
        if (s == null) return;
        try { s.close(); } catch (Exception ignored) { }
    }
}
