import { test } from "node:test";
import assert from "node:assert/strict";
import { EventEmitter } from "node:events";
import { setImmediate } from "node:timers/promises";
import { reportDetails, trackActivity } from "../Copilot/activity.mjs";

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

function connect(model) {
    const packets = [];
    const pipe = new EventEmitter();
    pipe.writable = true;
    pipe.write = packet => {
        assert.equal(packet.readUInt16LE(1), packet.length - 3);
        packets.push([packet[0], packet.toString("utf16le", 3)]);
    };
    const events = new EventEmitter();
    reportDetails({
        rpc: { model, metadata: { snapshot: async () => ({ workingDirectory: "C:\\start" }) } },
        on(callback) {
            events.on("event", callback);
            return () => events.off("event", callback);
        },
    }, pipe);
    return {
        packets,
        request: (...bytes) => pipe.emit("data", Buffer.from(bytes)),
        event: event => events.emit("event", event),
    };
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
