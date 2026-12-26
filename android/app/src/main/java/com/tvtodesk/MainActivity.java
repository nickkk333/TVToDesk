package com.tvtodesk;

import android.app.Activity;
import android.app.AlertDialog;
import android.content.Intent;
import android.graphics.Color;
import android.os.Bundle;
import android.text.InputType;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.view.WindowManager;
import android.widget.BaseAdapter;
import android.widget.Button;
import android.widget.CheckBox;
import android.widget.EditText;
import android.widget.FrameLayout;
import android.widget.LinearLayout;
import android.widget.ListView;
import android.widget.RadioButton;
import android.widget.RadioGroup;
import android.widget.TextView;

import java.util.ArrayList;
import java.util.Iterator;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;

/** Launcher screen: discovers Windows hosts on the LAN and starts a remote session. */
public final class MainActivity extends Activity implements DiscoveryClient.Listener {
    private static final long EXPIRE_NANOS = 7_000_000_000L;

    private Prefs prefs;
    private DiscoveryClient discovery;
    private DeviceAdapter adapter;
    private final Map<String, DeviceInfo> devices = new LinkedHashMap<>();

    private ListView listView;
    private TextView emptyView;
    private TextView statusView;
    private boolean autoFocusedOnce;
    private boolean wantListFocus;

    private final Runnable expiryTask = new Runnable() {
        @Override
        public void run() {
            long now = System.nanoTime();
            boolean changed = false;
            Iterator<Map.Entry<String, DeviceInfo>> it = devices.entrySet().iterator();
            while (it.hasNext()) {
                DeviceInfo d = it.next().getValue();
                if (now - d.lastSeenNanos > EXPIRE_NANOS) {
                    it.remove();
                    changed = true;
                }
            }
            if (changed) refreshListState();
            UiUtils.MAIN.postDelayed(this, 1000);
        }
    };

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        setContentView(R.layout.activity_main);

        prefs = new Prefs(this);
        listView = findViewById(R.id.device_list);
        emptyView = findViewById(R.id.empty_view);
        statusView = findViewById(R.id.status_view);

        adapter = new DeviceAdapter();
        listView.setAdapter(adapter);
        listView.setOnItemClickListener((parent, view, position, id) -> onDeviceClicked(adapter.getItem(position)));
        listView.setOnItemLongClickListener((parent, view, position, id) -> {
            showHostActions(adapter.getItem(position));
            return true;
        });

        Button manual = findViewById(R.id.btn_manual);
        Button refresh = findViewById(R.id.btn_refresh);
        Button settings = findViewById(R.id.btn_settings);
        manual.setOnClickListener(v -> showManualDialog());
        refresh.setOnClickListener(v -> restartDiscovery());
        settings.setOnClickListener(v -> showSettingsDialog());

        discovery = new DiscoveryClient(this, this);
        updateStatus();
    }

    @Override
    protected void onStart() {
        super.onStart();
        startDiscovery();
        UiUtils.MAIN.post(expiryTask);
    }

    @Override
    protected void onStop() {
        stopDiscovery();
        UiUtils.MAIN.removeCallbacks(expiryTask);
        super.onStop();
    }

    @Override
    protected void onResume() {
        super.onResume();
        if (wantListFocus) focusDeviceList();
    }

    @Override
    public void onWindowFocusChanged(boolean hasFocus) {
        super.onWindowFocusChanged(hasFocus);
        if (hasFocus && wantListFocus) focusDeviceList();
    }

    /**
     * Focuses the device list once the window's own default-focus pass has settled.
     * On return from a session Android's default focus lands on the first focusable
     * view in layout order (the "设置" button), and a re-discovered device may arrive
     * before or after that pass, so retry briefly until the list actually holds focus
     * (or the user has deliberately moved focus elsewhere).
     */
    private void focusDeviceList() {
        if (listView == null || devices.isEmpty()) return;
        scheduleListFocus(0);
    }

    private void scheduleListFocus(int attempt) {
        listView.postDelayed(() -> {
            if (isFinishing() || isDestroyed() || devices.isEmpty() || !wantListFocus) return;
            if (listView.hasFocus()) {
                // Only settle once the window itself has focus; a request issued just before
                // the window-focus gain is overwritten by the framework's default focus pass.
                if (hasWindowFocus()) wantListFocus = false;
                return;
            }
            View current = getCurrentFocus();
            boolean defaultFocus = current == null || current == listView
                    || current.getId() == R.id.btn_settings;
            if (defaultFocus) {
                if (listView.getSelectedItemPosition() < 0) listView.setSelection(0);
                listView.requestFocus();
            }
            if (defaultFocus && !listView.hasFocus() && attempt < 8) {
                scheduleListFocus(attempt + 1);
            } else if (!defaultFocus) {
                // The user deliberately moved focus elsewhere.
                wantListFocus = false;
            } else if (listView.hasFocus() && hasWindowFocus()) {
                wantListFocus = false;
            }
        }, attempt == 0 ? 100 : 200);
    }

    private void startDiscovery() {
        discovery.setPort(prefs.getDiscoveryPort());
        discovery.start();
        updateStatus();
    }

    private void restartDiscovery() {
        discovery.stop();
        devices.clear();
        refreshListState();
        autoFocusedOnce = false;
        startDiscovery();
    }

    private void stopDiscovery() {
        if (discovery != null) discovery.stop();
    }

    @Override
    public void onDevice(DeviceInfo d) {
        String key = (d.id == null || d.id.isEmpty()) ? ("ip:" + d.ip) : d.id;
        devices.put(key, d);
        refreshListState();
    }

    private void refreshListState() {
        adapter.notifyDataSetChanged();
        boolean empty = devices.isEmpty();
        emptyView.setVisibility(empty ? View.VISIBLE : View.GONE);
        listView.setVisibility(empty ? View.GONE : View.VISIBLE);
        updateStatus();
        if (!empty && (!autoFocusedOnce || wantListFocus)) {
            autoFocusedOnce = true;
            wantListFocus = true;
            focusDeviceList();
        }
    }

    private void updateStatus() {
        int count = devices.size();
        if (count == 0) {
            statusView.setText("正在搜索局域网电脑…（也可手动输入 IP 连接）");
        } else {
            statusView.setText(String.format(Locale.US, "发现 %d 台电脑 · 方向键选择，OK 连接（长按查看详情）", count));
        }
    }

    private String statusText(DeviceInfo d) {
        if (d.busy) return "使用中";
        if (d.pinRequired && prefs.getPin(d.id).isEmpty()) return "需配对码";
        return "可连接";
    }

    private void onDeviceClicked(DeviceInfo d) {
        if (d == null) return;
        if (d.busy) {
            UiUtils.toast(this, "这台电脑正在被其他设备控制");
            return;
        }
        String cached = prefs.getPin(d.id);
        if (d.pinRequired && cached.isEmpty()) {
            showPinDialog(d, null);
        } else {
            launchRemote(d, cached);
        }
    }

    private void showHostActions(DeviceInfo d) {
        if (d == null) return;
        String ipInfo = d.ip + ":" + d.controlPort + "  ·  " + d.screenWidth + "×" + d.screenHeight;
        new AlertDialog.Builder(this)
                .setTitle(d.name)
                .setMessage(ipInfo + "\n版本: " + (d.version.isEmpty() ? "未知" : d.version)
                        + "\n配对码: " + (d.pinRequired ? "需要" : "不需要")
                        + "\n声音回传: " + (d.audioAvailable ? "支持" : "不可用"))
                .setPositiveButton("连接", (dlg, w) -> onDeviceClicked(d))
                .setNeutralButton("清除已保存的配对码", (dlg, w) -> {
                    prefs.setPin(d.id, "");
                    UiUtils.toast(this, "已清除保存的配对码");
                    adapter.notifyDataSetChanged();
                })
                .setNegativeButton("关闭", null)
                .show();
    }

    private void showPinDialog(DeviceInfo d, Runnable onCancel) {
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
                .setTitle("输入配对码 - " + d.name)
                .setMessage("配对码显示在电脑端 TVToDesk Host 窗口中（4-8 位数字）。")
                .setView(box)
                .setPositiveButton("连接", null)
                .setNegativeButton("取消", (dlg, w) -> { if (onCancel != null) onCancel.run(); })
                .create();
        dialog.setOnShowListener(dlg -> {
            dialog.getButton(AlertDialog.BUTTON_POSITIVE).setOnClickListener(v -> {
                String pin = input.getText().toString().trim();
                if (pin.length() < 4 || pin.length() > 8) {
                    input.setError("请输入 4-8 位数字配对码");
                    return;
                }
                prefs.setPin(d.id, pin);
                dialog.dismiss();
                launchRemote(d, pin);
            });
            UiUtils.wireDialogEditor(input, dialog, null, null, null);
        });
        dialog.show();
        input.requestFocus();
    }

    private void showManualDialog() {
        LinearLayout box = new LinearLayout(this);
        box.setOrientation(LinearLayout.VERTICAL);
        box.setPadding(48, 24, 48, 0);

        TextView ipLabel = new TextView(this);
        ipLabel.setText("电脑 IP 地址");
        ipLabel.setTextColor(0xFF9FB3C8);
        ipLabel.setTextSize(15);
        box.addView(ipLabel);

        EditText ipInput = new EditText(this);
        ipInput.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_URI);
        ipInput.setHint("例如 192.168.1.10");
        ipInput.setText(prefs.getLastIp());
        ipInput.setTextColor(Color.WHITE);
        ipInput.setHintTextColor(0xFF94A3B8);
        ipInput.setSingleLine(true);
        box.addView(ipInput);

        TextView pinLabel = new TextView(this);
        pinLabel.setText("配对码（主机端 --no-pin 时可留空）");
        pinLabel.setTextColor(0xFF9FB3C8);
        pinLabel.setTextSize(15);
        pinLabel.setPadding(0, 22, 0, 0);
        box.addView(pinLabel);

        EditText pinInput = new EditText(this);
        pinInput.setInputType(InputType.TYPE_CLASS_NUMBER);
        pinInput.setHint("4-8 位数字");
        pinInput.setTextColor(Color.WHITE);
        pinInput.setHintTextColor(0xFF94A3B8);
        pinInput.setSingleLine(true);
        box.addView(pinInput);

        TextView note = new TextView(this);
        note.setText("默认端口: 发现 47820 / 控制 47821 / 视频 47822 / 音频 47823");
        note.setTextColor(0xFF64748B);
        note.setTextSize(13);
        note.setPadding(0, 18, 0, 0);
        box.addView(note);

        AlertDialog dialog = new AlertDialog.Builder(this)
                .setTitle("手动连接电脑")
                .setView(box)
                .setPositiveButton("连接", null)
                .setNegativeButton("取消", null)
                .create();
        dialog.show();
        attachManualHandler(dialog, ipInput, pinInput);
        UiUtils.wireDialogEditor(ipInput, dialog, pinInput, null, null);
        UiUtils.wireDialogEditor(pinInput, dialog, null, ipInput, null);
        ipInput.requestFocus();
    }

    private void attachManualHandler(AlertDialog dialog, EditText ipInput, EditText pinInput) {
        Button positive = dialog.getButton(AlertDialog.BUTTON_POSITIVE);
        positive.setOnClickListener(v -> {
            String ip = ipInput.getText().toString().trim();
            String pin = pinInput.getText().toString().trim();
            if (!isValidIpv4(ip)) {
                ipInput.setError("请输入有效的 IPv4 地址，例如 192.168.1.10");
                return;
            }
            if (!pin.isEmpty() && (pin.length() < 4 || pin.length() > 8)) {
                pinInput.setError("配对码为 4-8 位数字，或留空");
                return;
            }
            dialog.dismiss();
            prefs.setLastIp(ip);
            int discoverPort = prefs.getDiscoveryPort();
            String manualId = "manual:" + ip;
            DeviceInfo d = DeviceInfo.manual(ip, discoverPort, manualId);
            d.pinRequired = true;
            if (!pin.isEmpty()) prefs.setPin(manualId, pin);
            launchRemote(d, pin.isEmpty() ? prefs.getPin(manualId) : pin);
        });
    }

    private static boolean isValidIpv4(String s) {
        if (s == null || s.isEmpty() || s.length() > 15) return false;
        String[] parts = s.split("\\.", -1);
        if (parts.length != 4) return false;
        for (String p : parts) {
            if (p.isEmpty() || p.length() > 3) return false;
            for (int i = 0; i < p.length(); i++) if (!Character.isDigit(p.charAt(i))) return false;
            int v = Integer.parseInt(p);
            if (v < 0 || v > 255) return false;
        }
        return true;
    }

    private void showSettingsDialog() {
        LinearLayout box = new LinearLayout(this);
        box.setOrientation(LinearLayout.VERTICAL);
        int pad = (int) (24 * getResources().getDisplayMetrics().density);
        box.setPadding(pad, pad / 2, pad, 0);

        TextView qLabel = new TextView(this);
        qLabel.setText("视频画质（连接后可随时在工具栏切换）");
        qLabel.setTextColor(0xFF9FB3C8);
        qLabel.setTextSize(16);
        box.addView(qLabel);

        RadioGroup group = new RadioGroup(this);
        QualityProfiles current = prefs.getQuality();
        for (QualityProfiles q : QualityProfiles.values()) {
            RadioButton rb = new RadioButton(this);
            rb.setId(q.ordinal() + 1000);
            rb.setText(String.format(Locale.US, "%s（%d×%d @ %d fps，质量 %d）", q.label, q.width, q.height, q.fps, q.quality));
            rb.setTextColor(Color.WHITE);
            rb.setTextSize(17);
            rb.setPadding(0, 16, 0, 16);
            rb.setChecked(q == current);
            group.addView(rb);
        }
        box.addView(group);

        CheckBox audio = new CheckBox(this);
        audio.setText("播放电脑声音（WASAPI 回环采集）");
        audio.setTextColor(Color.WHITE);
        audio.setTextSize(17);
        audio.setChecked(prefs.isAudioEnabled());
        audio.setPadding(0, 24, 0, 12);
        box.addView(audio);

        TextView ports = new TextView(this);
        ports.setText("发现端口 UDP " + prefs.getDiscoveryPort()
                + " · 控制 " + (prefs.getDiscoveryPort() + 1)
                + " · 视频 " + (prefs.getDiscoveryPort() + 2)
                + " · 音频 " + (prefs.getDiscoveryPort() + 3));
        ports.setTextColor(0xFF64748B);
        ports.setTextSize(13);
        box.addView(ports);

        new AlertDialog.Builder(this)
                .setTitle("设置")
                .setView(box)
                .setPositiveButton("保存", (dlg, w) -> {
                    int checked = group.getCheckedRadioButtonId();
                    int idx = checked - 1000;
                    if (idx >= 0 && idx < QualityProfiles.values().length) {
                        prefs.setQuality(QualityProfiles.values()[idx]);
                    }
                    prefs.setAudioEnabled(audio.isChecked());
                    UiUtils.toast(this, "设置已保存");
                })
                .setNegativeButton("取消", null)
                .show();
    }

    private void launchRemote(DeviceInfo d, String pin) {
        Intent intent = new Intent(this, RemoteActivity.class);
        intent.putExtra(RemoteActivity.EXTRA_IP, d.ip);
        intent.putExtra(RemoteActivity.EXTRA_CONTROL_PORT, d.controlPort);
        intent.putExtra(RemoteActivity.EXTRA_VIDEO_PORT, d.videoPort);
        intent.putExtra(RemoteActivity.EXTRA_AUDIO_PORT, d.audioPort);
        intent.putExtra(RemoteActivity.EXTRA_HOST_ID, d.id);
        intent.putExtra(RemoteActivity.EXTRA_NAME, d.name);
        intent.putExtra(RemoteActivity.EXTRA_PIN, pin == null ? "" : pin);
        intent.putExtra(RemoteActivity.EXTRA_PIN_REQUIRED, d.pinRequired);
        intent.putExtra(RemoteActivity.EXTRA_AUDIO_AVAILABLE, d.audioAvailable);
        intent.putExtra(RemoteActivity.EXTRA_SCREEN_W, d.screenWidth);
        intent.putExtra(RemoteActivity.EXTRA_SCREEN_H, d.screenHeight);
        wantListFocus = true;
        startActivity(intent);
    }

    private final class DeviceAdapter extends BaseAdapter {
        @Override
        public int getCount() { return devices.size(); }

        @Override
        public DeviceInfo getItem(int position) {
            int i = 0;
            for (DeviceInfo d : devices.values()) {
                if (i++ == position) return d;
            }
            return null;
        }

        @Override
        public long getItemId(int position) { return position; }

        @Override
        public View getView(int position, View convertView, ViewGroup parent) {
            View v = convertView;
            if (v == null) v = getLayoutInflater().inflate(R.layout.item_device, parent, false);
            DeviceInfo d = getItem(position);
            if (d == null) return v;

            TextView icon = v.findViewById(R.id.item_icon);
            TextView name = v.findViewById(R.id.item_name);
            TextView detail = v.findViewById(R.id.item_detail);
            TextView status = v.findViewById(R.id.item_status);

            String n = d.name == null ? "PC" : d.name.trim();
            icon.setText(n.length() >= 2 ? n.substring(0, 2).toUpperCase(Locale.ROOT) : n.toUpperCase(Locale.ROOT));
            name.setText(n);
            detail.setText(String.format(Locale.US, "%s:%d  ·  %d×%d  ·  声音%s",
                    d.ip, d.controlPort, d.screenWidth, d.screenHeight,
                    d.audioAvailable ? "可用" : "不可用"));
            String st = statusText(d);
            status.setText(st);
            if ("可连接".equals(st)) status.setTextColor(0xFF4ADE80);
            else if ("需配对码".equals(st)) status.setTextColor(0xFFFBBF24);
            else status.setTextColor(0xFFF87171);
            return v;
        }
    }
}
