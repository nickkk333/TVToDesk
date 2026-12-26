// End-to-end protocol test for TVToDesk Host.
// Usage: node tests/integration-test.mjs [hostIp] [pin] [saveFrame.jpg]
import dgram from 'node:dgram';
import net from 'node:net';
import { spawnSync } from 'node:child_process';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';

const HOST_IP = process.argv[2] || '127.0.0.1';
const PIN = process.argv[3] && process.argv[3] !== '-' ? process.argv[3] : '';
const FRAME_OUT = process.argv[4] || path.join(os.tmpdir(), 'tvtodesk-frame.jpg');
const DISCOVERY_PORT = 47820;
const CONTROL_PORT = 47821;
const VIDEO_PORT = 47822;
const AUDIO_PORT = 47823;

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
let passed = 0;
function check(cond, label, extra = '') {
  if (cond) { passed++; console.log(`  PASS  ${label}${extra ? '  (' + extra + ')' : ''}`); }
  else { console.log(`  FAIL  ${label}${extra ? '  (' + extra + ')' : ''}`); process.exitCode = 1; }
}

class SocketReader {
  constructor(socket) {
    this.socket = socket;
    this.buf = Buffer.alloc(0);
    this.closed = false;
    this.err = null;
    this._notify = null;
    socket.on('data', (d) => { this.buf = Buffer.concat([this.buf, d]); this._wake(); });
    socket.on('end', () => { this.closed = true; this._wake(); });
    socket.on('close', () => { this.closed = true; this._wake(); });
    socket.on('error', (e) => { this.err = e; this.closed = true; this._wake(); });
  }
  _wake() { const n = this._notify; this._notify = null; if (n) n(); }
  async _wait(ms) {
    if (this.err) throw this.err;
    if (this.closed) throw new Error('socket closed');
    await new Promise((resolve, reject) => {
      const timer = setTimeout(() => { this._notify = null; reject(new Error('socket timeout')); }, Math.max(1, ms));
      this._notify = () => { clearTimeout(timer); resolve(); };
    });
  }
  async readLine(timeoutMs = 5000) {
    const deadline = Date.now() + timeoutMs;
    for (;;) {
      const i = this.buf.indexOf(0x0a);
      if (i >= 0) {
        const line = this.buf.subarray(0, i).toString('utf8').replace(/\r$/, '');
        this.buf = this.buf.subarray(i + 1);
        return line;
      }
      if (this.err) throw this.err;
      if (this.closed) throw new Error('socket closed');
      if (Date.now() >= deadline) throw new Error('readLine timeout');
      await this._wait(deadline - Date.now());
    }
  }
  async readExact(n, timeoutMs = 5000) {
    const deadline = Date.now() + timeoutMs;
    while (this.buf.length < n) {
      if (this.err) throw this.err;
      if (this.closed) throw new Error('socket closed');
      if (Date.now() >= deadline) throw new Error('readExact timeout');
      await this._wait(deadline - Date.now());
    }
    const out = this.buf.subarray(0, n);
    this.buf = this.buf.subarray(n);
    return out;
  }
  async readFrame(timeoutMs = 5000) {
    const lenBuf = await this.readExact(4, timeoutMs);
    const len = lenBuf.readInt32BE(0);
    if (len <= 0 || len > 16 * 1024 * 1024) throw new Error('invalid frame length ' + len);
    return await this.readExact(len, timeoutMs);
  }
}

function connect(port, host = HOST_IP, timeout = 4000) {
  return new Promise((resolve, reject) => {
    const s = net.createConnection({ host, port });
    const t = setTimeout(() => { s.destroy(); reject(new Error(`connect ${host}:${port} timeout`)); }, timeout);
    s.once('connect', () => { clearTimeout(t); s.setNoDelay(true); resolve(s); });
    s.once('error', (e) => { clearTimeout(t); reject(e); });
  });
}

function jpegSize(buf) {
  if (buf[0] !== 0xff || buf[1] !== 0xd8) return null;
  let i = 2;
  while (i + 9 < buf.length) {
    if (buf[i] !== 0xff) { i++; continue; }
    const m = buf[i + 1];
    if (m === 0xd8 || m === 0x01 || (m >= 0xd0 && m <= 0xd7)) { i += 2; continue; }
    const len = buf.readUInt16BE(i + 2);
    if ([0xc0, 0xc1, 0xc2, 0xc3, 0xc5, 0xc6, 0xc7, 0xc9, 0xca, 0xcb, 0xcd, 0xce, 0xcf].includes(m)) {
      return { height: buf.readUInt16BE(i + 5), width: buf.readUInt16BE(i + 7), bytes: buf.length };
    }
    i += 2 + len;
  }
  return null;
}

function discover(timeoutMs = 2500) {
  return new Promise((resolve, reject) => {
    const sock = dgram.createSocket({ type: 'udp4', reuseAddr: true });
    const hosts = [];
    sock.on('message', (msg, rinfo) => {
      try {
        const j = JSON.parse(msg.toString('utf8'));
        if (j.magic === 'TVTODESK_HOST_V1') hosts.push({ ...j, sourceIp: rinfo.address });
      } catch { /* ignore */ }
    });
    sock.bind(0, () => {
      sock.setBroadcast(true);
      const req = Buffer.from('TVTODESK_DISCOVER_V1');
      sock.send(req, DISCOVERY_PORT, '255.255.255.255', () => {});
      setTimeout(() => { sock.close(); resolve(hosts); }, timeoutMs);
    });
    sock.on('error', reject);
  });
}

function fitBox(screenW, screenH, boxW, boxH) {
  const scale = Math.min(1, Math.min(boxW / screenW, boxH / screenH));
  return { width: Math.max(2, Math.round(screenW * scale)), height: Math.max(2, Math.round(screenH * scale)) };
}

function cursorPos() {
  const r = spawnSync('powershell', ['-NoProfile', '-Command',
    'Add-Type -AssemblyName System.Windows.Forms; ' +
    'Add-Type -Namespace Native -Name Dpi -MemberDefinition \'[DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr v);\'; ' +
    '[Native.Dpi]::SetProcessDpiAwarenessContext([IntPtr](-4)) | Out-Null; ' +
    '$p=[System.Windows.Forms.Cursor]::Position; Write-Output "$($p.X),$($p.Y)"'],
    { encoding: 'utf8', timeout: 15000 });
  const m = /(\d+),(\d+)/.exec(r.stdout || '');
  if (!m) throw new Error('cannot read cursor: ' + r.stdout + r.stderr);
  return { x: Number(m[1]), y: Number(m[2]) };
}

async function main() {
  console.log(`== TVToDesk Host integration test ==  target=${HOST_IP} pin=${PIN ? '***' : '(none)'}`);
  console.log('\n[1] UDP discovery');
  const found = await discover();
  const dev = found[0];
  check(!!dev, 'discovery response received', dev ? `${dev.name} @ ${dev.sourceIp} busy=${dev.busy} pinRequired=${dev.pinRequired} audio=${dev.audioAvailable}` : 'none');
  if (dev) {
    check(dev.controlPort === CONTROL_PORT && dev.videoPort === VIDEO_PORT && dev.audioPort === AUDIO_PORT, 'advertised ports');
    check(dev.pinRequired === !!PIN, 'pinRequired flag matches test expectation');
  }
  const targetIp = dev ? dev.sourceIp : HOST_IP;

  console.log('\n[2] Control handshake / auth / busy');
  const ctl = await connect(CONTROL_PORT, targetIp);
  const ctlR = new SocketReader(ctl);
  const hello = { type: 'hello', name: 'IntegrationTest', pin: PIN, localCursor: true, video: { width: 1280, height: 720, fps: 24, quality: 65 } };
  ctl.write(JSON.stringify(hello) + '\n');
  const welcomeLine = await ctlR.readLine(6000);
  const welcome = JSON.parse(welcomeLine);
  check(welcome.type === 'welcome', 'welcome received', welcome.type === 'welcome' ? welcome.session.slice(0, 8) + '… ' + welcome.screenWidth + 'x' + welcome.screenHeight : welcomeLine);
  if (welcome.type !== 'welcome') throw new Error('handshake failed: ' + welcomeLine);

  const busySock = await connect(CONTROL_PORT, targetIp);
  const busyR = new SocketReader(busySock);
  busySock.write(JSON.stringify(hello) + '\n');
  const busyLine = JSON.parse(await busyR.readLine(4000));
  check(busyLine.type === 'error' && busyLine.code === 'BUSY', 'second session rejected with BUSY', busyLine.code);
  busySock.destroy();

  console.log('\n[3] Control ping/pong + video stream');
  ctl.write(JSON.stringify({ type: 'ping' }) + '\n');
  const pong = JSON.parse(await ctlR.readLine(4000));
  check(pong.type === 'pong', 'ping answered with pong');

  const video = await connect(VIDEO_PORT, targetIp);
  video.write(`TVTODESK_VIDEO_V1 ${welcome.session}\n`);
  const videoR = new SocketReader(video);
  const frameDims = [];
  let t0 = Date.now(), frames = 0, lastFrame = null, firstFrameMs = 0;
  while (Date.now() - t0 < 3000) {
    const f = await videoR.readFrame(5000);
    if (!frames) firstFrameMs = Date.now() - t0;
    frames++;
    lastFrame = f;
    if (frames === 1 || frames % 5 === 0) frameDims.push(jpegSize(f));
  }
  const info = jpegSize(lastFrame);
  check(!!info, 'JPEG frames received', info ? `${info.width}x${info.height}, ${(info.bytes / 1024).toFixed(0)} KB, ${(frames / ((Date.now() - t0) / 1000)).toFixed(1)} fps, first frame ${firstFrameMs} ms` : 'invalid');
  const exp1280 = fitBox(welcome.screenWidth, welcome.screenHeight, 1280, 720);
  check(info && info.width === exp1280.width && info.height === exp1280.height, 'JPEG fits requested 1280x720 box and keeps desktop aspect', info ? `${info.width}x${info.height}, expected ${exp1280.width}x${exp1280.height}` : '');
  check(frames >= 20, 'frame rate >= ~7 fps in test environment', `${(frames / ((Date.now() - t0) / 1000)).toFixed(1)} fps with ${frames} frames`);
  if (lastFrame) fs.writeFileSync(FRAME_OUT, lastFrame);

  console.log('\n[4] Live video reconfiguration');
  ctl.write(JSON.stringify({ type: 'config', video: { width: 960, height: 540, fps: 20, quality: 55 } }) + '\n');
  const exp960 = fitBox(welcome.screenWidth, welcome.screenHeight, 960, 540);
  let newInfo = null;
  const tConfig = Date.now();
  while (Date.now() - tConfig < 5000) {
    const f = await videoR.readFrame(5000);
    const d = jpegSize(f);
    if (d && d.width === exp960.width && d.height === exp960.height) { newInfo = d; lastFrame = f; break; }
  }
  check(!!newInfo, 'new resolution applied without reconnect', newInfo ? `${newInfo.width}x${newInfo.height}, ${(newInfo.bytes / 1024).toFixed(0)} KB` : 'not seen');
  const ack = JSON.parse(await ctlR.readLine(4000));
  check(ack.type === 'configAck' && ack.video.width === 960, 'configAck received', ack.type);
  ctl.write(JSON.stringify({ type: 'config', video: { width: 1280, height: 720, fps: 24, quality: 65 } }) + '\n');
  await ctlR.readLine(4000);

  console.log('\n[5] Mouse input injection');
  const before = cursorPos();
  const screenW = welcome.screenWidth, screenH = welcome.screenHeight;
  ctl.write(JSON.stringify({ type: 'mouse', action: 'move', x: 0.25, y: 0.25 }) + '\n');
  await sleep(350);
  const abs = cursorPos();
  check(Math.abs(abs.x - Math.round(0.25 * (screenW - 1))) <= 3 && Math.abs(abs.y - Math.round(0.25 * (screenH - 1))) <= 3,
    'absolute move', `cursor ${before.x},${before.y} -> ${abs.x},${abs.y}, expected ~${Math.round(0.25 * (screenW - 1))},${Math.round(0.25 * (screenH - 1))}`);
  ctl.write(JSON.stringify({ type: 'mouse', action: 'moveRel', dx: 120, dy: 45 }) + '\n');
  await sleep(350);
  const rel = cursorPos();
  const dx = rel.x - abs.x, dy = rel.y - abs.y;
  check(dx > 40 && dy > 15 && dx <= 600 && dy <= 230,
    'relative move (direction and magnitude; Windows pointer speed may scale it)',
    `${abs.x},${abs.y} -> ${rel.x},${rel.y} (sent +120,+45)`);

  // Burst of absolute moves (~70 Hz, similar to a fast USB mouse with the TV connected
  // with localCursor=true): the host must keep up, land on the final position, and the
  // control channel must still answer pings.
  const burstCount = 60;
  const tBurst = Date.now();
  for (let i = 1; i <= burstCount; i++) {
    const t = i / burstCount;
    ctl.write(JSON.stringify({ type: 'mouse', action: 'move', x: 0.2 + 0.6 * t, y: 0.7 - 0.4 * t }) + '\n');
    await sleep(12);
  }
  await sleep(300);
  const burst = cursorPos();
  const burstExpX = Math.round(0.8 * (screenW - 1)), burstExpY = Math.round(0.3 * (screenH - 1));
  check(Math.abs(burst.x - burstExpX) <= 4 && Math.abs(burst.y - burstExpY) <= 4,
    'rapid absolute move burst lands on the final position',
    `${burstCount} moves in ${Date.now() - tBurst} ms -> cursor ${burst.x},${burst.y}, expected ~${burstExpX},${burstExpY}`);
  ctl.write(JSON.stringify({ type: 'ping' }) + '\n');
  const burstPong = JSON.parse(await ctlR.readLine(4000));
  check(burstPong.type === 'pong', 'control channel responsive after move burst', burstPong.type);

  ctl.write(JSON.stringify({ type: 'mouse', action: 'move', x: before.x / Math.max(1, screenW - 1), y: before.y / Math.max(1, screenH - 1) }) + '\n');
  await sleep(200);

  console.log('\n[6] Audio loopback stream');
  if (!welcome.audioAvailable) {
    console.log('  SKIP  host reports no audio output device');
  } else {
    const audio = await connect(AUDIO_PORT, targetIp);
    audio.write(`TVTODESK_AUDIO_V1 ${welcome.session}\n`);
    const audioR = new SocketReader(audio);
    const { spawn } = await import('node:child_process');
    const rate = 44100, seconds = 2, n = rate * seconds;
    const wav = path.join(os.tmpdir(), 'tvtodesk-test-tone.wav');
    const wavBuf = Buffer.alloc(44 + n * 2);
    wavBuf.write('RIFF', 0); wavBuf.writeUInt32LE(36 + n * 2, 4); wavBuf.write('WAVE', 8); wavBuf.write('fmt ', 12);
    wavBuf.writeUInt32LE(16, 16); wavBuf.writeUInt16LE(1, 20); wavBuf.writeUInt16LE(1, 22); wavBuf.writeUInt32LE(rate, 24);
    wavBuf.writeUInt32LE(rate * 2, 28); wavBuf.writeUInt16LE(2, 32); wavBuf.writeUInt16LE(16, 34); wavBuf.write('data', 36); wavBuf.writeUInt32LE(n * 2, 40);
    for (let i = 0; i < n; i++) wavBuf.writeInt16LE(Math.round(Math.sin(2 * Math.PI * 440 * i / rate) * 14000), 44 + i * 2);
    fs.writeFileSync(wav, wavBuf);
    const player = spawn('powershell', ['-NoProfile', '-Command',
      `$p=New-Object System.Media.SoundPlayer '${wav}'; $p.PlayLooping(); Start-Sleep -Milliseconds 4500; $p.Stop()`], { windowsHide: true });
    let chunks = 0, bytes = 0, nonzero = 0, peak = 0, badLength = 0;
    t0 = Date.now();
    const deadline = Date.now() + 6000;
    while (Date.now() < deadline) {
      let chunk;
      try { chunk = await audioR.readFrame(chunks === 0 ? 3000 : 1000); } catch (e) { if (String(e.message).includes('timeout')) break; throw e; }
      chunks++; bytes += chunk.length;
      if (chunk.length % 4 !== 0 || chunk.length > 4096) badLength++;
      let localPeak = 0;
      for (let i = 0; i + 1 < chunk.length; i += 2) {
        const s = Math.abs(chunk.readInt16LE(i));
        if (s > localPeak) localPeak = s;
      }
      if (localPeak > 200) nonzero++;
      if (localPeak > peak) peak = localPeak;
      if (chunks >= 120) break;
    }
    const elapsed = (Date.now() - t0) / 1000;
    console.log(`       audio chunks=${chunks} bytes=${bytes} in ${elapsed.toFixed(2)}s, chunksWithSignal=${nonzero}, peak=${peak}`);
    check(chunks > 10, 'audio PCM chunks received', `${chunks} chunks`);
    if (badLength) console.log(`       note: ${badLength} chunks were not 20ms-sized (possible partial reads)`);
    check(nonzero > 0, 'loopback captured test tone (non-silent samples)', `peak=${peak}`);
    audio.destroy();
    try { player.kill(); } catch {}
  }

  console.log('\n[7] Session teardown');
  ctl.end();
  await sleep(600);
  let videoEnded = false;
  const endDeadline = Date.now() + 3000;
  while (Date.now() < endDeadline) {
    try { await videoR.readFrame(800); } catch (e) { videoEnded = true; break; }
  }
  check(videoEnded, 'video stream closes when control session ends');
  video.destroy();

  if (PIN) {
    console.log('\n[8] PIN throttling');
    const wrongPin = PIN === '0000' ? '1111' : '0000';
    let sawBadPin = 0, sawTooMany = 0;
    for (let i = 0; i < 5; i++) {
      const s = await connect(CONTROL_PORT, targetIp);
      const r = new SocketReader(s);
      s.write(JSON.stringify({ ...hello, pin: wrongPin }) + '\n');
      const line = JSON.parse(await r.readLine(4000));
      if (line.code === 'BAD_PIN') sawBadPin++;
      else if (line.code === 'TOO_MANY_ATTEMPTS') sawTooMany++;
      s.destroy();
    }
    check(sawBadPin === 5, '5 wrong PINs answer BAD_PIN', `badPin=${sawBadPin} tooMany=${sawTooMany}`);
    const s6 = await connect(CONTROL_PORT, targetIp);
    const r6 = new SocketReader(s6);
    s6.write(JSON.stringify({ ...hello, pin: wrongPin }) + '\n');
    const l6 = JSON.parse(await r6.readLine(4000));
    check(l6.code === 'TOO_MANY_ATTEMPTS', '6th attempt is locked out with TOO_MANY_ATTEMPTS', l6.code);
    s6.destroy();
  }

  console.log(`\n== Done: ${passed} checks passed${process.exitCode ? ' (with failures)' : ''} ==`);
  if (fs.existsSync(FRAME_OUT)) console.log(`Saved last frame: ${FRAME_OUT}`);
}

main().then(() => { if (process.exitCode) process.exit(process.exitCode); }).catch((e) => { console.error('\nTEST ERROR:', e); process.exit(1); });
