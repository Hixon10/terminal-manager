import { createConnection } from "node:net";
import { joinSession } from "@microsoft/copilot-sdk/extension";
import { monitorSession } from "./activity.mjs";

const session = await joinSession({});

if (process.platform === "win32" && process.env.WT_SESSION) {
    monitorSession(session, () => createConnection("\\\\.\\pipe\\TerminalManager.Copilot.v1"));
}
