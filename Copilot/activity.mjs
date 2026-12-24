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
