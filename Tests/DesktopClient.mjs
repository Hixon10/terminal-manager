import { createConnection } from "node:net";
import { monitorSession } from "../Copilot/activity.mjs";

// A stand-in for the CLI inside a real Windows Terminal, with no account or model calls.
let emit;
const session = {
    sessionId: "desktop-sync-test",
    rpc: {
        metadata: { snapshot: async () => ({ workingDirectory: process.cwd() }) },
        model: { getCurrent: async () => ({ modelId: "test-model", reasoningEffort: "high" }) },
    },
    on(callback) {
        emit = callback;
        return () => { emit = undefined; };
    },
};

const question = { requestId: "approval" };
monitorSession(session, () => {
    const pipe = createConnection("\\\\.\\pipe\\TerminalManager.Copilot.v1");
    // Answer while the manager is down, after the first successful Sync.
    pipe.once("data", () => pipe.once("close", () => emit({ type: "permission.completed", data: question })));
    return pipe;
});
emit({ type: "user.message" });
emit({ type: "permission.requested", data: question });
process.stdin.resume();
