// A TCP forwarder for the e2e run: it listens on one port and pipes every connection to a target host and port, byte for byte.
// The edge that holds a snapshot (scripts/web-e2e.sh and CI's `web` job) reaches the real API through it. The run waits until that
// edge has taken a snapshot, then stops the forwarder: its connections close and its port refuses (CI), or its container's name
// stops resolving (web-e2e.sh), so the edge's next connect fails at once, its breaker goes Down, and it answers the five public
// reads from the snapshot. It is a test tool: it logs nothing about a connection and keeps no data.
//   node apps/web/scripts/tcp-forward.mjs <listen-port> <target-host> <target-port> [bind-address=127.0.0.1] [control-port]
// With a control port it can also be cut and restored while the run goes on (the edge that queues requests while its API is down,
// e2e/offline-queue.spec.ts): `POST /cut` stops listening and drops every connection, so the next connect is refused, `POST /restore`
// listens on the same port again, and `GET /state` says `up` or `cut`. The control port is on the bind address too, for the run's own
// network (a throwaway docker network, or 127.0.0.1 on a CI runner): it is a test tool and has no other protection.
import { createServer as createHttpServer } from 'node:http';
import { createServer, connect } from 'node:net';
import { fileURLToPath } from 'node:url';

const USAGE = 'usage: node tcp-forward.mjs <listen-port> <target-host> <target-port> [bind-address] [control-port]';

const port = (text) => (/^\d{1,5}$/.test(text ?? '') && Number(text) >= 1 && Number(text) <= 65535 ? Number(text) : null);

// The command line as options, or an Error that says the usage.
export function parseArgs(args) {
  if (args.length < 3 || args.length > 5) {
    throw new Error(USAGE);
  }
  const listenPort = port(args[0]);
  const targetPort = port(args[2]);
  const controlPort = args[4] === undefined ? null : port(args[4]);
  if (listenPort === null || targetPort === null || !args[1] || (args[4] !== undefined && (controlPort === null || controlPort === listenPort))) {
    throw new Error(USAGE);
  }
  const options = { listenPort, targetHost: args[1], targetPort, bindHost: args[3] ?? '127.0.0.1' };
  return controlPort === null ? options : { ...options, controlPort };
}

// Starts the forwarder. `listenPort` 0 takes a free port (the tests). `stop()` closes the server and destroys every connection; `cut()` does
// the same and `restore()` listens again on the port it had (the port is the same, so a client that retries gets through). `controlPort`
// (0 takes a free one) starts the HTTP control described above.
export async function forward({ listenPort, bindHost, targetHost, targetPort, controlPort }) {
  const sockets = new Set();
  const track = (socket) => {
    sockets.add(socket);
    socket.once('close', () => sockets.delete(socket));
    // An error on one side ends the pair; it never stops the forwarder.
    socket.on('error', () => socket.destroy());
  };
  let server = null;
  const listen = (wanted) =>
    new Promise((resolve, reject) => {
      const next = createServer((client) => {
        track(client);
        const upstream = connect(targetPort, targetHost);
        track(upstream);
        client.pipe(upstream);
        upstream.pipe(client);
        client.once('close', () => upstream.destroy());
        upstream.once('close', () => client.destroy());
      });
      next.once('error', reject);
      next.listen(wanted, bindHost, () => {
        server = next;
        resolve(next.address().port);
      });
    });
  const port = await listen(listenPort);
  const cut = () =>
    new Promise((done) => {
      const closing = server;
      server = null;
      if (closing === null) {
        done();
        return;
      }
      closing.close(() => done());
      for (const socket of sockets) {
        socket.destroy();
      }
    });
  const restore = async () => {
    if (server === null) {
      await listen(port);
    }
  };

  let control = null;
  let controlAt = null;
  if (controlPort !== undefined) {
    control = createHttpServer((request, response) => {
      const answer = (status, text) => {
        response.writeHead(status, { 'content-type': 'text/plain' });
        response.end(text);
      };
      const path = (request.url ?? '').split('?')[0];
      if (request.method === 'GET' && path === '/state') {
        answer(200, server === null ? 'cut' : 'up');
      } else if (request.method === 'POST' && path === '/cut') {
        void cut().then(() => answer(200, 'cut'));
      } else if (request.method === 'POST' && path === '/restore') {
        restore().then(
          () => answer(200, 'up'),
          () => answer(500, 'could not listen again'),
        );
      } else {
        answer(404, 'not found');
      }
    });
    controlAt = await new Promise((resolve, reject) => {
      control.once('error', reject);
      control.listen(controlPort, bindHost, () => resolve(control.address().port));
    });
  }

  return {
    port,
    controlPort: controlAt,
    cut,
    restore,
    stop: async () => {
      await cut();
      if (control !== null) {
        await new Promise((done) => {
          control.close(() => done());
          control.closeAllConnections();
        });
      }
    },
  };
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
  if (forwarder.controlPort !== null) {
    console.log(`tcp-forward: control on ${options.bindHost}:${forwarder.controlPort}`);
  }
  for (const signal of ['SIGTERM', 'SIGINT']) {
    process.once(signal, () => void forwarder.stop().then(() => process.exit(0)));
  }
}
