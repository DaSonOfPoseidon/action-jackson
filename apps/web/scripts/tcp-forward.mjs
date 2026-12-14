// A TCP forwarder for the e2e run: it listens on one port and pipes every connection to a target host and port, byte for byte.
// The edge that holds a snapshot (scripts/web-e2e.sh and CI's `web` job) reaches the real API through it. The run waits until that
// edge has taken a snapshot, then stops the forwarder: its connections close and its port refuses (CI), or its container's name
// stops resolving (web-e2e.sh), so the edge's next connect fails at once, its breaker goes Down, and it answers the five public
// reads from the snapshot. It is a test tool: it logs nothing about a connection and keeps no data.
//   node apps/web/scripts/tcp-forward.mjs <listen-port> <target-host> <target-port> [bind-address=127.0.0.1]
import { createServer, connect } from 'node:net';
import { fileURLToPath } from 'node:url';

const USAGE = 'usage: node tcp-forward.mjs <listen-port> <target-host> <target-port> [bind-address]';

const port = (text) => (/^\d{1,5}$/.test(text ?? '') && Number(text) >= 1 && Number(text) <= 65535 ? Number(text) : null);

// The command line as options, or an Error that says the usage.
export function parseArgs(args) {
  if (args.length < 3 || args.length > 4) {
    throw new Error(USAGE);
  }
  const listenPort = port(args[0]);
  const targetPort = port(args[2]);
  if (listenPort === null || targetPort === null || !args[1]) {
    throw new Error(USAGE);
  }
  return { listenPort, targetHost: args[1], targetPort, bindHost: args[3] ?? '127.0.0.1' };
}

// Starts the forwarder. `listenPort` 0 takes a free port (the tests). `stop()` closes the server and destroys every connection.
export function forward({ listenPort, bindHost, targetHost, targetPort }) {
  const sockets = new Set();
  const track = (socket) => {
    sockets.add(socket);
    socket.once('close', () => sockets.delete(socket));
    // An error on one side ends the pair; it never stops the forwarder.
    socket.on('error', () => socket.destroy());
  };
  const server = createServer((client) => {
    track(client);
    const upstream = connect(targetPort, targetHost);
    track(upstream);
    client.pipe(upstream);
    upstream.pipe(client);
    client.once('close', () => upstream.destroy());
    upstream.once('close', () => client.destroy());
  });
  return new Promise((resolve, reject) => {
    server.once('error', reject);
    server.listen(listenPort, bindHost, () => {
      resolve({
        port: server.address().port,
        stop: () =>
          new Promise((done) => {
            server.close(() => done());
            for (const socket of sockets) {
              socket.destroy();
            }
          }),
      });
    });
  });
}

// Run as a command: the line it prints is what the e2e run waits for, and a signal stops it.
if (process.argv[1] === fileURLToPath(import.meta.url)) {
  let options;
  try {
    options = parseArgs(process.argv.slice(2));
  } catch (error) {
    console.error(error.message);
    process.exit(2);
  }
  const forwarder = await forward(options);
  console.log(`tcp-forward: listening on ${options.bindHost}:${forwarder.port}`);
  for (const signal of ['SIGTERM', 'SIGINT']) {
    process.once(signal, () => void forwarder.stop().then(() => process.exit(0)));
  }
}
