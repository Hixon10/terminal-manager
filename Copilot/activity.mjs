const prompts = new Set([
    "permission", "user_input", "elicitation", "exit_plan_mode",
    "auto_mode_switch", "auto_mode_recovery_consent", "session_limits_exhausted",
]);

export function trackActivity() {
    let running = false;
    const pending = new Set();

    return event => {
        const [kind, change] = event.type.split(".");
        if (prompts.has(kind)) {
            const key = kind + ":" + event.data.requestId;
            if (change === "requested") pending.add(key);
            if (change === "completed") pending.delete(key);
        } else if (!event.agentId) {
            switch (event.type) {
                case "user.message":
                case "assistant.turn_start":
                    running = true;
                    break;
                case "assistant.idle":
                    running = false;
                    break;
                case "session.idle":
                case "session.shutdown":
                case "session.error":
                case "abort":
                    running = false;
                    pending.clear();
                    break;
            }
        }

        return pending.size ? 2 : running ? 1 : 0;
    };
}

export function monitorSession(session, createPipe) {
    // The activity and pending approvals belong to the CLI, not to a pipe connection.
    const update = trackActivity();
    const details = {};
    let status = 0;
    let pipe, report, retry;
    let delay = 250;
    let stopped = false;

    const unsubscribe = session.on(event => {
        if (!event.agentId && event.type === "session.shutdown") {
            stopped = true;
            clearTimeout(retry);
            pipe?.destroy();
            unsubscribe();
            return;
        }

        const next = update(event);
        if (next !== status) {
            status = next;
            if (report && pipe.writable) pipe.write(Buffer.from([status]));
        }
        if (event.agentId) return;
        if (event.type === "session.context_changed") {
            details.cwd = event.data.cwd;
        } else if (event.type === "session.model_change") {
            details.model = { modelId: event.data.newModel, reasoningEffort: event.data.reasoningEffort };
        } else {
            return;
        }
        report?.();
    });

    function connect() {
        pipe = createPipe();
        pipe.unref();
        pipe.on("error", () => {}); // A missing manager also emits close.
        pipe.once("connect", () => {
            const header = Buffer.alloc(5);
            header.writeUInt32LE(process.ppid);
            header[4] = status;
            pipe.write(header);
            report = reportDetails(session, pipe, details);
        });
        pipe.once("data", () => { delay = 250; });
        pipe.once("close", () => {
            pipe = report = undefined;
            if (stopped) return;
            retry = setTimeout(connect, delay);
            retry.unref();
            delay = Math.min(delay * 2, 5000);
        });
    }

    connect();
}

function reportDetails(session, pipe, details) {
    const folder = 0xff, model = 0xfe, sessionId = 0xfd, effort = 0xfc;
    const reported = new Map();
    let models = [];

    function send(kind, value) {
        if (!pipe.writable || !reported.has(kind) || reported.get(kind) === value ||
            typeof value !== "string" || (!value && kind !== effort) || value.length > 32767) return;
        reported.set(kind, value);
        const packet = Buffer.alloc(3 + 2 * value.length);
        packet[0] = kind;
        packet.writeUInt16LE(packet.length - 3, 1);
        packet.write(value, 3, "utf16le");
        pipe.write(packet);
    }

    function report() {
        send(sessionId, session.sessionId);
        send(folder, details.cwd);
        const selected = details.model;
        if (selected?.modelId) {
            send(model, models.find(item => item?.id === selected.modelId)?.name || selected.modelId);
            send(effort, selected.reasoningEffort ?? "");
        }
    }

    // Refresh cached values on each connection without overwriting a newer live event.
    async function readFolder() {
        const previous = details.cwd;
        let directory;
        try {
            directory = (await session.rpc.metadata.snapshot()).workingDirectory;
        } catch {
            directory = previous ?? process.cwd();
        }
        if (pipe.writable && details.cwd === previous && directory) {
            details.cwd = directory;
            report();
        }
    }

    async function readModel() {
        const previous = details.model;
        try {
            const current = await session.rpc.model.getCurrent();
            if (pipe.writable && details.model === previous && current.modelId) details.model = current;
        } catch {
            // Older SDKs may only expose model changes.
        }
        if (!pipe.writable) return;
        report();
        try {
            const { list } = await session.rpc.model.list();
            if (Array.isArray(list)) models = list;
            report();
        } catch {
            // The model identifier still works without a catalog.
        }
    }

    // Only managed sessions receive requests. A byte stream can split or combine them.
    pipe.on("data", request => {
        for (const kind of request) {
            if (![folder, model, sessionId, effort].includes(kind) || reported.has(kind)) continue;
            const needModel = !reported.has(model) && !reported.has(effort);
            reported.set(kind, null);
            if (kind === folder) void readFolder();
            if ((kind === model || kind === effort) && needModel) void readModel();
        }
        report();
    });
    return report;
}
