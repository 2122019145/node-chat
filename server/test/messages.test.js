'use strict';

/**
 * 消息收发的端到端回归测试：覆盖私聊/群聊的公共字段校验与消息组装。
 * 用于保护 _parseMessagePayload / _buildMessage 重构后的行为不变。
 */

const test = require('node:test');
const assert = require('node:assert');
const fs = require('fs');
const os = require('os');
const path = require('path');
const net = require('net');

const { createChatServer } = require('../src/server');
const { connect } = require('../src/client-lib');

function tmpDir(name) {
  return fs.mkdtempSync(path.join(os.tmpdir(), `nc-${name}-`));
}

async function freePort() {
  for (let i = 0; i < 60; i++) {
    const port = 20000 + Math.floor(Math.random() * 9000);
    const ok = await new Promise((resolve) => {
      const probe = net.createServer();
      probe.once('error', () => resolve(false));
      probe.listen(port, '127.0.0.1', () => probe.close(() => resolve(true)));
    });
    if (ok) return port;
  }
  throw new Error('找不到可用端口');
}

async function boot() {
  const dataDir = tmpDir('msg');
  const port = await freePort();
  const server = await createChatServer({ host: '127.0.0.1', port, dataDir, demo: false });
  return server;
}

async function openClient(server, username) {
  return connect({ host: '127.0.0.1', port: server.port, username, password: '' });
}

function expectError(promise, code) {
  return assert.rejects(promise, (err) => {
    assert.match(err.message, new RegExp(code, 'i'));
    return true;
  });
}

test('私聊：文本与附件字段完整，ACL 不允许给自己发', async () => {
  const server = await boot();
  const alice = await openClient(server, 'msg_alice');
  const bob = await openClient(server, 'msg_bob');
  try {
    const ack = await alice.sendTo('msg_bob', '你好 bob');
    assert.strictEqual(ack.ok, true);
    assert.strictEqual(ack.delivered, undefined); // 在线时与旧行为一致，不带 delivered=false
    const got = await bob.waitFor((m) => m.from === 'msg_alice' && m.text === '你好 bob');
    assert.strictEqual(got.to, 'msg_bob');
    assert.strictEqual(got.id.startsWith('m'), true);
    assert.deepStrictEqual(Object.keys(got).slice(0, 5), ['id', 'from', 'to', 'text', 'ts']);

    // 附件：image + file 都应原样带入消息
    const file = { url: '/files/demo.txt', name: 'demo.txt', size: 3, mime: 'text/plain' };
    await alice.sendTo('msg_bob', '', 'data:image/png;base64,AAAA');
    const withImage = await bob.waitFor((m) => m.image === 'data:image/png;base64,AAAA');
    assert.strictEqual(withImage.text, '');

    // file 走底层请求（client-lib 的 sendTo 只支持 image）
    const ackFile = await alice._request('msg', { to: 'msg_bob', text: '', file });
    assert.strictEqual(ackFile.ok, true);
    const withFile = await bob.waitFor((m) => m.file && m.file.url === '/files/demo.txt');
    assert.strictEqual(withFile.file.name, 'demo.txt');

    // 旧字段别名 fileUrl/fileName 仍兼容并归一为 file 对象
    await alice._request('msg', { to: 'msg_bob', text: '', fileUrl: '/files/old.bin', fileName: 'old.bin' });
    const withLegacy = await bob.waitFor((m) => m.file && m.file.url === '/files/old.bin');
    assert.deepStrictEqual(withLegacy.file, { url: '/files/old.bin', name: 'old.bin', size: 0 });

    await expectError(alice.sendTo('msg_alice', '给自己'), '不能给自己发私聊');
    await expectError(alice._request('msg', { to: 'msg_bob', text: '' }), '消息内容长度');
    await expectError(alice._request('msg', { to: 'msg_bob', text: '', image: 'not-a-data-url' }), '图片格式非法');
    await expectError(alice._request('msg', { to: 'msg_bob', text: '', file: { url: 'not-a-url', name: 'x' } }), '文件引用格式非法');
    await expectError(alice._request('msg', { to: 'msg_bob', text: 'hi', mentions: ['bad name!'] }), '成员列表非法');
  } finally {
    alice.close();
    bob.close();
    await server.stop();
  }
});

test('群聊：未加入报 not_in_room，加入后广播；字段顺序与私聊一致', async () => {
  const server = await boot();
  const alice = await openClient(server, 'grp_alice');
  const bob = await openClient(server, 'grp_bob');
  try {
    await expectError(alice.sendToRoom('devtest', 'hi'), '请先 join');

    await alice.joinRoom('devtest');
    await bob.joinRoom('devtest');
    const ack = await alice.sendToRoom('devtest', '大家好');
    assert.strictEqual(ack.ok, true);
    assert.strictEqual(ack.kind, 'group');
    const got = await bob.waitFor((m) => m.room === 'devtest' && m.text === '大家好');
    assert.strictEqual(got.from, 'grp_alice');
    assert.deepStrictEqual(Object.keys(got).slice(0, 5), ['id', 'room', 'from', 'text', 'ts']);

    // 群附件与空内容校验走同一套公共校验
    const ackUpload = await alice._request('group', {
      room: 'devtest',
      text: '',
      file: { url: '/files/g.pdf', name: 'g.pdf', size: 10, mime: 'application/pdf' },
      mentions: ['grp_bob'],
    });
    assert.strictEqual(ackUpload.ok, true);
    const withFile = await bob.waitFor((m) => m.file && m.file.url === '/files/g.pdf');
    assert.deepStrictEqual(withFile.mentions, ['grp_bob']);

    await expectError(alice._request('group', { room: 'devtest', text: '' }), '消息内容长度');
    await expectError(alice._request('group', { room: 'devtest', text: '', video: 'data:text/plain;base64,AA' }), '视频格式非法');
    await expectError(alice._request('group', { room: 'devtest', text: '', videoUrl: 'http://x/a.mp4' }), '视频地址非法');
  } finally {
    alice.close();
    bob.close();
    await server.stop();
  }
});
