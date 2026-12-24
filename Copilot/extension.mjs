import { createConnection } from "node:net";
import { joinSession } from "@microsoft/copilot-sdk/extension";
import { trackActivity } from "./activity.mjs";

const session = await joinSession({});

if (process.platform === "win32" && process.env.WT_SESSION) {
    const pipe = createConnection("\\\\.\\pipe\\TerminalManager.Copilot.v1");
    pipe.on("error", () => {}); // The manager is optional and can exit at any time.
    const update = trackActivity();
    let status = 0;
    const header = Buffer.alloc(5);
    header.writeUInt32LE(process.ppid);
    pipe.write(header);

    const folderMessage = 0xff;
    pipe.once("data", async request => {
        if (request[0] !== folderMessage) return;

        let lastFolder;
        const report = folder => {
            if (!folder || folder.length > 32767 || folder === lastFolder || !pipe.writable) return;
            lastFolder = folder;
            const packet = Buffer.alloc(3 + 2 * folder.length);
            packet[0] = folderMessage;
            packet.writeUInt16LE(packet.length - 3, 1);
            packet.write(folder, 3, "utf16le");
            pipe.write(packet);
        };
        const stop = session.on(event => {
            if (!event.agentId && event.type === "session.context_changed") report(event.data.cwd);
        });
        pipe.once("close", stop);

        // A /cd event received while the snapshot is in flight is more recent.
        try {
            const snapshot = await session.rpc.metadata.snapshot();
            if (!lastFolder) report(snapshot.workingDirectory);
        } catch {
            if (!lastFolder) report(process.cwd());
        }
    });

    const unsubscribe = session.on(event => {
        const next = update(event);
        if (status !== next && pipe.writable) {
            status = next;
            pipe.write(Buffer.from([status]));
        }
    });
    pipe.once("close", unsubscribe);
}
