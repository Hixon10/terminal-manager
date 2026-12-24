import { createConnection } from "node:net";
import { joinSession } from "@microsoft/copilot-sdk/extension";
import { reportDetails, trackActivity } from "./activity.mjs";

const session = await joinSession({});

if (process.platform === "win32" && process.env.WT_SESSION) {
    const pipe = createConnection("\\\\.\\pipe\\TerminalManager.Copilot.v1");
    pipe.on("error", () => {}); // The manager is optional and can exit at any time.
    const update = trackActivity();
    let status = 0;
    const header = Buffer.alloc(5);
    header.writeUInt32LE(process.ppid);
    pipe.write(header);
    reportDetails(session, pipe);

    const unsubscribe = session.on(event => {
        const next = update(event);
        if (status !== next && pipe.writable) {
            status = next;
            pipe.write(Buffer.from([status]));
        }
    });
    pipe.once("close", unsubscribe);
}
