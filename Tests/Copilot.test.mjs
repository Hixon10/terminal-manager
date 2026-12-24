import { test } from "node:test";
import assert from "node:assert/strict";
import { trackActivity } from "../Copilot/activity.mjs";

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
