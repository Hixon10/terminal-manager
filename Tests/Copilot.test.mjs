import { test } from "node:test";
import assert from "node:assert/strict";
import { EventEmitter } from "node:events";
import { setImmediate } from "node:timers/promises";
import { monitorSession, trackActivity } from "../Copilot/activity.mjs";

const idle = 0, running = 1, blocked = 2;

test("model turns and subagent completion do not end foreground work", () => {
    const update = trackActivity();
    assert.equal(update({ type: "user.message" }), running);
    assert.equal(update({ type: "assistant.turn_end" }), running);
    assert.equal(update({ type: "assistant.idle", agentId: "child" }), running);
    assert.equal(update({ type: "assistant.idle" }), idle);
});

test("overlapping questions and approvals block until the last answer", () => {
    const update = trackActivity();
    const send = (type, requestId) => update({ type, data: { requestId } });
    send("assistant.turn_start");
    assert.equal(send("permission.requested", "one"), blocked);
    assert.equal(send("permission.requested", "two"), blocked);
    assert.equal(send("user_input.requested", "one"), blocked);
    assert.equal(send("permission.completed", "two"), blocked);
    assert.equal(send("user_input.completed", "one"), blocked);
    assert.equal(send("permission.completed", "one"), running);
});

test("aborting a pending request does not leave the next prompt blocked", () => {
    const update = trackActivity();
    assert.equal(update({ type: "elicitation.requested", data: { requestId: "one" } }), blocked);
    assert.equal(update({ type: "abort" }), idle);
    assert.equal(update({ type: "assistant.turn_start" }), running);
    assert.equal(update({ type: "session.idle" }), idle);
});

function testPipe() {
    const pipe = new EventEmitter();
    pipe.writable = true;
    pipe.packets = [];
    pipe.statuses = [];
    pipe.unref = () => {};
    pipe.destroy = () => {
        pipe.writable = false;
        pipe.emit("close");
    };
    pipe.request = (...bytes) => pipe.emit("data", Buffer.from(bytes));
    pipe.write = packet => {
        assert.ok(pipe.writable);
        if (!pipe.header) {
            assert.equal(packet.length, 5);
            assert.equal(packet.readUInt32LE(), process.ppid);
            pipe.header = packet;
            return;
        }
        if (packet.length === 1) {
            pipe.statuses.push(packet[0]);
            return;
        }
        assert.equal(packet.readUInt16LE(1), packet.length - 3);
        pipe.packets.push([packet[0], packet.toString("utf16le", 3)]);
    };
    return pipe;
}

function start(model) {
    const pipes = [];
    const events = new EventEmitter();
    const rpc = { model, metadata: { snapshot: async () => ({ workingDirectory: "C:\\start" }) } };
    monitorSession({
        sessionId: "test-session",
        rpc,
        on(callback) {
            events.on("event", callback);
            return () => events.off("event", callback);
        },
    }, () => {
        const pipe = testPipe();
        pipes.push(pipe);
        return pipe;
    });
    return {
        pipes,
        rpc,
        event: event => events.emit("event", event),
        listeners: () => events.listenerCount("event"),
    };
}

function connect(model) {
    const { pipes: [pipe], event } = start(model);
    pipe.emit("connect");
    return { packets: pipe.packets, request: pipe.request, event };
}

test("model names are opt-in and follow only the foreground session", async () => {
    const { packets, request, event } = connect({
        getCurrent: async () => ({ modelId: "first" }),
        list: async () => ({ list: [{ id: "first", name: "First Model" }, { id: "second", name: "Second Model" }] }),
    });
    request(0xff);
    await setImmediate();
    assert.deepEqual(packets, [[0xff, "C:\\start"]]);

    request(0xfe);
    await setImmediate();
    assert.deepEqual(packets.at(-1), [0xfe, "First Model"]);
    event({ type: "session.model_change", agentId: "child", data: { newModel: "second" } });
    assert.deepEqual(packets.at(-1), [0xfe, "First Model"]);
    event({ type: "session.model_change", data: { newModel: "second" } });
    assert.deepEqual(packets.at(-1), [0xfe, "Second Model"]);
});

test("live folder and model changes beat late snapshots without a model catalog", async () => {
    const { packets, request, event } = connect({ getCurrent: async () => ({ modelId: "old" }) });
    request(0xff, 0xfe);
    event({ type: "session.context_changed", data: { cwd: "C:\\next" } });
    event({ type: "session.model_change", data: { newModel: "new-model" } });
    await setImmediate();
    assert.deepEqual(packets, [[0xff, "C:\\next"], [0xfe, "new-model"]]);
});

test("session identity and reasoning effort are requested separately and effort can be cleared", async () => {
    const { packets, request, event } = connect({
        getCurrent: async () => ({ modelId: "first", reasoningEffort: "high" }),
    });
    request(0xfe);
    await setImmediate();
    assert.deepEqual(packets, [[0xfe, "first"]]);
    request(0xfd, 0xfc, 0xfc, 0xfd);
    assert.deepEqual(packets.slice(1), [[0xfd, "test-session"], [0xfc, "high"]]);
    event({ type: "session.model_change", data: { newModel: "second" } });
    assert.deepEqual(packets.slice(3), [[0xfe, "second"], [0xfc, ""]]);
});

test("a late manager and a replacement manager both get live state, not a replay", async t => {
    t.mock.timers.enable({ apis: ["setTimeout"] });
    const { pipes, event, listeners, rpc } = start({
        getCurrent: async () => ({ modelId: "first" }),
        list: async () => ({ list: [{ id: "second", name: "Second Model" }] }),
    });
    pipes[0].emit("error", new Error("manager not running"));
    pipes[0].destroy();
    event({ type: "user.message" });
    event({ type: "permission.requested", data: { requestId: "one" } });
    t.mock.timers.tick(250);
    const first = pipes[1];
    event({ type: "user_input.requested", data: { requestId: "two" } });
    assert.equal(first.header, undefined);
    first.emit("connect");
    assert.equal(first.header[4], blocked);
    assert.deepEqual(first.packets, []);
    first.request(0xff, 0xfe, 0xfd, 0xfc);
    await setImmediate();
    assert.deepEqual(Object.fromEntries(first.packets), {
        0xff: "C:\\start", 0xfe: "first", 0xfd: "test-session", 0xfc: "",
    });
    event({ type: "permission.completed", data: { requestId: "one" } });
    assert.deepEqual(first.statuses, []);
    first.destroy();

    event({ type: "user_input.completed", data: { requestId: "two" } });
    event({ type: "session.context_changed", data: { cwd: "C:\\another folder" } });
    event({ type: "session.model_change", data: { newModel: "second", reasoningEffort: "medium" } });
    // The manager can recover the offline changes even if the SDK reads fail.
    delete rpc.model.getCurrent;
    delete rpc.metadata.snapshot;
    t.mock.timers.tick(250);
    const second = pipes[2];
    second.emit("connect");
    assert.equal(second.header[4], running);
    second.request(0xff, 0xfe);
    second.request(0xfd, 0xfc);
    await setImmediate();
    assert.deepEqual(Object.fromEntries(second.packets), {
        0xff: "C:\\another folder", 0xfe: "Second Model", 0xfd: "test-session", 0xfc: "medium",
    });
    assert.equal(listeners(), 1);
    event({ type: "session.idle" });
    assert.deepEqual(second.statuses, [idle]);
    event({ type: "session.shutdown" });
    assert.equal(listeners(), 0);
    assert.equal(second.writable, false);
    t.mock.timers.tick(60000);
    assert.equal(pipes.length, 3);
});

test("a fresh connection can correct previously reported folder and model values", async t => {
    t.mock.timers.enable({ apis: ["setTimeout"] });
    const { pipes, event } = start({ getCurrent: async () => ({ modelId: "current" }) });
    pipes[0].emit("connect");
    pipes[0].request(0xff, 0xfe);
    event({ type: "session.context_changed", data: { cwd: "C:\\old" } });
    event({ type: "session.model_change", data: { newModel: "old" } });
    pipes[0].destroy();
    t.mock.timers.tick(250);
    pipes[1].emit("connect");
    pipes[1].request(0xff, 0xfe);
    await setImmediate();
    assert.deepEqual(Object.fromEntries(pipes[1].packets), { 0xff: "C:\\start", 0xfe: "current" });
    event({ type: "session.shutdown" });
});

test("repeated failures back off and shutdown cancels a pending retry", t => {
    t.mock.timers.enable({ apis: ["setTimeout"] });
    const { pipes, event } = start();
    for (const delay of [250, 500, 1000, 2000, 4000, 5000, 5000]) {
        const count = pipes.length;
        pipes.at(-1).destroy();
        t.mock.timers.tick(delay - 1);
        assert.equal(pipes.length, count);
        t.mock.timers.tick(1);
        assert.equal(pipes.length, count + 1);
    }
    pipes.at(-1).destroy();
    event({ type: "session.shutdown" });
    t.mock.timers.tick(60000);
    assert.equal(pipes.length, 8);
});
