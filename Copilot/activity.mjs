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

export function reportDetails(session, pipe) {
    const folder = 0xff, model = 0xfe;
    const reported = new Map();
    let modelId;
    let models = [];

    function send(kind, value) {
        if (!pipe.writable || !reported.has(kind) || reported.get(kind) === value ||
            typeof value !== "string" || !value || value.length > 32767) return;
        reported.set(kind, value);
        const packet = Buffer.alloc(3 + 2 * value.length);
        packet[0] = kind;
        packet.writeUInt16LE(packet.length - 3, 1);
        packet.write(value, 3, "utf16le");
        pipe.write(packet);
    }

    function reportModel(id) {
        if (!id) return;
        modelId = id;
        send(model, models.find(item => item?.id === id)?.name || id);
    }

    async function readFolder() {
        let cwd;
        try {
            cwd = (await session.rpc.metadata.snapshot()).workingDirectory;
        } catch {
            cwd = process.cwd();
        }
        if (!reported.get(folder)) send(folder, cwd);
    }

    async function readModel() {
        try {
            const current = await session.rpc.model.getCurrent();
            modelId ??= current.modelId;
        } catch {
            // Older SDKs may only expose model changes.
        }
        reportModel(modelId);
        try {
            const { list } = await session.rpc.model.list();
            if (Array.isArray(list)) models = list;
            // A selection made while either RPC was in flight takes precedence.
            reportModel(modelId);
        } catch {
            // The model identifier still works without a catalog.
        }
    }

    // Only managed sessions receive requests. A byte stream can split or combine them.
    pipe.on("data", request => {
        for (const kind of request) {
            if ((kind !== folder && kind !== model) || reported.has(kind)) continue;
            reported.set(kind, null);
            if (kind === folder) void readFolder();
            else void readModel();
        }
    });
    const stop = session.on(event => {
        if (event.agentId) return;
        if (event.type === "session.context_changed") send(folder, event.data.cwd);
        if (event.type === "session.model_change") reportModel(event.data.newModel);
    });
    pipe.once("close", stop);
}
