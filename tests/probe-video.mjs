// Quick probe: time to first video frame from the host.
// Usage: node tests/probe-video.mjs <ip> <pin> <waitSeconds>
import net from 'node:net';

const ip = process.argv[2] || '127.0.0.1';
const pin = process.argv[3] || '';
const waitS = Number(process.argv[4] || 15);
const t0 = Date.now();
const log = (...a) => console.log(`[+${((Date.now() - t0) / 1000).toFixed(2)}s]`, ...a);

const ctl = net.createConnection({ host: ip, port: 47821 }, () => {
  log('control connected');
  ctl.write(JSON.stringify({ type: 'hello', name: 'Probe', pin, video: { width: 1280, height: 720, fps: 24, quality: 65 } }) + '\n');
});
let buf = '';
let wel = null;
ctl.on('data', (d) => {
  buf += d.toString('utf8');
  let i;
  while ((i = buf.indexOf('\n')) >= 0) {
    const line = buf.slice(0, i); buf = buf.slice(i + 1);
    log('control <-', line.slice(0, 120));
    const o = JSON.parse(line);
    if (o.type === 'welcome') { wel = o; startVideo(); }
  }
});
ctl.on('close', () => log('control closed'));
ctl.on('error', (e) => log('control error', e.message));

function startVideo() {
  log('connecting video port', wel.videoPort);
  const v = net.createConnection({ host: ip, port: wel.videoPort }, () => {
    log('video connected');
    v.write(`TVTODESK_VIDEO_V1 ${wel.session}\n`);
  });
  let b = Buffer.alloc(0), frames = 0;
  v.on('data', (d) => {
    b = Buffer.concat([b, d]);
    while (b.length >= 4) {
      const n = b.readInt32BE(0);
      if (n <= 0 || n > 16e6) { log('bad length', n); process.exit(1); }
      if (b.length < 4 + n) break;
      b = b.subarray(4 + n);
      frames++;
      if (frames === 1 || frames % 10 === 0) log(`frame #${frames} ${n} bytes`);
    }
  });
  v.on('error', (e) => log('video error', e.message));
  v.on('close', () => log('video closed'));
}

setTimeout(() => { log('probe done'); process.exit(0); }, waitS * 1000);
