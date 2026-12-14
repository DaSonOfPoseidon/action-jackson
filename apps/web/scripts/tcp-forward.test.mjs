// The TCP forwarder of the e2e run (scripts/tcp-forward.mjs): the edge that holds a snapshot reaches the real API through it, and the
// run cuts the API off by stopping it. node --test, no dependency.
import assert from 'node:assert/strict';
import { createServer, connect } from 'node:net';
import { test } from 'node:test';
import { forward, parseArgs } from './tcp-forward.mjs';

const listening = (server) => new Promise((resolve) => server.listen(0, '127.0.0.1', () => resolve(server.address().port)));
const closed = (server) => new Promise((resolve) => server.close(resolve));

// An echo server standing in for the API.
async function echo() {
  const server = createServer((socket) => socket.pipe(socket));
  return { server, port: await listening(server) };
}

function roundTrip(port, text) {
  return new Promise((resolve, reject) => {
    const socket = connect(port, '127.0.0.1', () => socket.write(text));
    socket.once('data', (data) => {
      socket.destroy();
      resolve(data.toString());
    });
    socket.once('error', reject);
  });
}

test('it passes bytes both ways to the target', async () => {
  const target = await echo();
  const forwarder = await forward({ listenPort: 0, bindHost: '127.0.0.1', targetHost: '127.0.0.1', targetPort: target.port });
  try {
    assert.equal(await roundTrip(forwarder.port, 'hello'), 'hello');
  } finally {
    await forwarder.stop();
    await closed(target.server);
  }
});

test('stopping it closes the connections it holds and refuses new ones: the cut the e2e run needs', async () => {
  const target = await echo();
  const forwarder = await forward({ listenPort: 0, bindHost: '127.0.0.1', targetHost: '127.0.0.1', targetPort: target.port });
  const port = forwarder.port;
  const open = connect(port, '127.0.0.1');
  await new Promise((resolve) => open.once('connect', resolve));
  const ended = new Promise((resolve) => open.once('close', resolve));
  await forwarder.stop();
  await ended;
  await assert.rejects(roundTrip(port, 'x'), { code: 'ECONNREFUSED' });
  await closed(target.server);
});

test('a target that refuses closes the client at once and does not stop the forwarder', async () => {
  const dead = createServer();
  const deadPort = await listening(dead);
  await closed(dead);
  const forwarder = await forward({ listenPort: 0, bindHost: '127.0.0.1', targetHost: '127.0.0.1', targetPort: deadPort });
  try {
    const socket = connect(forwarder.port, '127.0.0.1');
    await new Promise((resolve) => socket.once('close', resolve));
    const again = connect(forwarder.port, '127.0.0.1');
    await new Promise((resolve) => again.once('connect', resolve));
    again.destroy();
  } finally {
    await forwarder.stop();
  }
});

test('the arguments are a listen port, a target host and port, and an optional bind address; anything else is refused', () => {
  assert.deepEqual(parseArgs(['8080', 'api', '8081', '0.0.0.0']), { listenPort: 8080, targetHost: 'api', targetPort: 8081, bindHost: '0.0.0.0' });
  assert.deepEqual(parseArgs(['8080', '127.0.0.1', '8110']), { listenPort: 8080, targetHost: '127.0.0.1', targetPort: 8110, bindHost: '127.0.0.1' });
  for (const bad of [[], ['8080'], ['8080', 'api'], ['x', 'api', '1'], ['0', 'api', '1'], ['70000', 'api', '1'], ['1', '', '1'], ['1', 'api', '0'], ['1', 'api', '1', '2', '3']]) {
    assert.throws(() => parseArgs(bad), /usage/i, JSON.stringify(bad));
  }
});
