package com.tvtodesk;

/** Android KeyEvent keyCode -> Windows virtual-key code mapping. */
public final class KeyMap {
    private KeyMap() {}

    /** Returns a Windows VK code, or 0 when the key should be handled by Android (e.g. volume). */
    public static int toWindowsVk(int keyCode) {
        if (keyCode >= android.view.KeyEvent.KEYCODE_A && keyCode <= android.view.KeyEvent.KEYCODE_Z) {
            return 0x41 + (keyCode - android.view.KeyEvent.KEYCODE_A);
        }
        if (keyCode >= android.view.KeyEvent.KEYCODE_0 && keyCode <= android.view.KeyEvent.KEYCODE_9) {
            return 0x30 + (keyCode - android.view.KeyEvent.KEYCODE_0);
        }
        if (keyCode >= android.view.KeyEvent.KEYCODE_NUMPAD_0 && keyCode <= android.view.KeyEvent.KEYCODE_NUMPAD_9) {
            return 0x60 + (keyCode - android.view.KeyEvent.KEYCODE_NUMPAD_0);
        }
        if (keyCode >= android.view.KeyEvent.KEYCODE_F1 && keyCode <= android.view.KeyEvent.KEYCODE_F12) {
            return 0x70 + (keyCode - android.view.KeyEvent.KEYCODE_F1);
        }
        switch (keyCode) {
            case android.view.KeyEvent.KEYCODE_NUMPAD_ADD: return 0x6B;
            case android.view.KeyEvent.KEYCODE_NUMPAD_SUBTRACT: return 0x6D;
            case android.view.KeyEvent.KEYCODE_NUMPAD_MULTIPLY: return 0x6A;
            case android.view.KeyEvent.KEYCODE_NUMPAD_DIVIDE: return 0x6F;
            case android.view.KeyEvent.KEYCODE_NUMPAD_COMMA: return 0x6C;
            case android.view.KeyEvent.KEYCODE_NUMPAD_DOT: return 0x6E;
            case android.view.KeyEvent.KEYCODE_NUMPAD_ENTER:
            case android.view.KeyEvent.KEYCODE_ENTER:
            case android.view.KeyEvent.KEYCODE_DPAD_CENTER: return 0x0D;
            // Android's KEYCODE_DEL is the physical Backspace key; Delete is KEYCODE_FORWARD_DEL.
            case android.view.KeyEvent.KEYCODE_DEL: return 0x08;
            case android.view.KeyEvent.KEYCODE_FORWARD_DEL: return 0x2E;
            case android.view.KeyEvent.KEYCODE_BACK: return 0x1B;
            case android.view.KeyEvent.KEYCODE_ESCAPE: return 0x1B;
            case android.view.KeyEvent.KEYCODE_TAB: return 0x09;
            case android.view.KeyEvent.KEYCODE_SPACE: return 0x20;
            case android.view.KeyEvent.KEYCODE_INSERT: return 0x2D;
            case android.view.KeyEvent.KEYCODE_PAGE_UP: return 0x21;
            case android.view.KeyEvent.KEYCODE_PAGE_DOWN: return 0x22;
            case android.view.KeyEvent.KEYCODE_MOVE_HOME: return 0x24;
            case android.view.KeyEvent.KEYCODE_MOVE_END: return 0x23;
            case android.view.KeyEvent.KEYCODE_DPAD_UP: return 0x26;
            case android.view.KeyEvent.KEYCODE_DPAD_DOWN: return 0x28;
            case android.view.KeyEvent.KEYCODE_DPAD_LEFT: return 0x25;
            case android.view.KeyEvent.KEYCODE_DPAD_RIGHT: return 0x27;
            case android.view.KeyEvent.KEYCODE_SHIFT_LEFT: return 0xA0;
            case android.view.KeyEvent.KEYCODE_SHIFT_RIGHT: return 0xA1;
            case android.view.KeyEvent.KEYCODE_CTRL_LEFT: return 0xA2;
            case android.view.KeyEvent.KEYCODE_CTRL_RIGHT: return 0xA3;
            case android.view.KeyEvent.KEYCODE_ALT_LEFT: return 0xA4;
            case android.view.KeyEvent.KEYCODE_ALT_RIGHT: return 0xA5;
            case android.view.KeyEvent.KEYCODE_META_LEFT: return 0x5B;
            case android.view.KeyEvent.KEYCODE_META_RIGHT: return 0x5C;
            case android.view.KeyEvent.KEYCODE_CAPS_LOCK: return 0x14;
            case android.view.KeyEvent.KEYCODE_NUM_LOCK: return 0x90;
            case android.view.KeyEvent.KEYCODE_SCROLL_LOCK: return 0x91;
            case android.view.KeyEvent.KEYCODE_SYSRQ: return 0x2C;
            case android.view.KeyEvent.KEYCODE_BREAK: return 0x03;
            case android.view.KeyEvent.KEYCODE_MINUS: return 0xBD;
            case android.view.KeyEvent.KEYCODE_EQUALS: return 0xBB;
            case android.view.KeyEvent.KEYCODE_LEFT_BRACKET: return 0xDB;
            case android.view.KeyEvent.KEYCODE_RIGHT_BRACKET: return 0xDD;
            case android.view.KeyEvent.KEYCODE_BACKSLASH: return 0xDC;
            case android.view.KeyEvent.KEYCODE_SEMICOLON: return 0xBA;
            case android.view.KeyEvent.KEYCODE_APOSTROPHE: return 0xDE;
            case android.view.KeyEvent.KEYCODE_GRAVE: return 0xC0;
            case android.view.KeyEvent.KEYCODE_COMMA: return 0xBC;
            case android.view.KeyEvent.KEYCODE_PERIOD: return 0xBE;
            case android.view.KeyEvent.KEYCODE_SLASH: return 0xBF;
            case android.view.KeyEvent.KEYCODE_AT: return 0x32;
            case android.view.KeyEvent.KEYCODE_PLUS: return 0xBB;
            case android.view.KeyEvent.KEYCODE_STAR: return 0x38;
            case android.view.KeyEvent.KEYCODE_POUND: return 0x33;
            case android.view.KeyEvent.KEYCODE_MEDIA_PLAY_PAUSE: return 0xB3;
            case android.view.KeyEvent.KEYCODE_MEDIA_NEXT: return 0xB0;
            case android.view.KeyEvent.KEYCODE_MEDIA_PREVIOUS: return 0xB1;
            case android.view.KeyEvent.KEYCODE_MEDIA_STOP: return 0xB2;
            case android.view.KeyEvent.KEYCODE_MEDIA_PLAY: return 0xFA;
            default: return 0;
        }
    }
}
