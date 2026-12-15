// The host takes one pending request at a time and resumes the await only
// after the engine records a reading. No worker can call the device directly.
const __ateQueue = (() => {
    let pending = null, finished = false, error = null;
    function submit(request) {
        if (pending || finished) throw new Error("Await each SDK operation before starting the next");
        return new Promise(resolve => { pending = { request, resolve }; });
    }
    function start(station, serial) {
        const task = flow(station, serial);
        if (task && typeof task.next === "function") {
            sequence = task;
            return false;
        }
        if (!task || typeof task.then !== "function") throw new Error("Expected async flow or generator");
        task.then(() => { finished = true; }, reason => {
            error = reason instanceof Error ? reason : new Error(String(reason));
        });
        return true;
    }
    function take() {
        if (error) throw error;
        if (finished && pending) throw new Error("Missing await for SDK operation");
        if (finished) return "";
        if (!pending) throw new Error("Flow awaits an unsupported operation");
        return JSON.stringify(pending.request);
    }
    function complete(value, pass, raw, json, period, clock, firstSample) {
        const { request, resolve } = pending;
        pending = null;
        const samples = JSON.parse(json);
        const waveform = samples ? Object.freeze({ samples: Object.freeze(samples), period, ...(clock ? { clock, firstSample } : {}) }) : null;
        resolve(Object.freeze({
            value, pass, raw, waveform, label: request.Label, unit: request.Unit,
            low: request.Low, high: request.High, verdict: pass ? "Pass" : "Fail"
        }));
    }
    return Object.freeze({ submit, start, take, complete });
})();

function __ateStart(station, serial) { return __ateQueue.start(station, serial); }
function __ateTake() { return __ateQueue.take(); }
function __ateComplete(...args) { __ateQueue.complete(...args); }

const ate = Object.freeze({
    ...__ateCommon,
    device(role) {
        const route = __ateConfig.routes.find(r => r.Role === role);
        if (!route) throw new Error("Unknown virtual device " + role);
        return Object.freeze({
            role, channel: route.Channel, unit: route.Unit,
            read(command, argument, options = {}) {
                const { label = role + "." + command, item = "identity", unit = route.Unit,
                    low, high, timeoutMs = 5000, delayMs = 0 } = options;
                if (typeof command !== "string" || !command.trim() || ![argument, low, high].every(Number.isFinite))
                    throw new Error("Expected command, finite argument and limits");
                return __ateQueue.submit({ Label: label, Command: role + "." + command, Argument: argument,
                    Item: item, Unit: unit, Low: low, High: high, TimeoutMs: timeoutMs, DelayMs: delayMs });
            }
        });
    },
    run(name, argument, options) {
        const spec = __ateConfig.library.find(item => item.Name === name);
        if (!spec || !Number.isFinite(argument) || argument < spec.Min || argument > spec.Max)
            throw new Error("Unknown item or argument outside library range: " + name);
        if (spec.ResultRange && (options?.low < spec.ResultRange.Low || options?.high > spec.ResultRange.High))
            throw new Error("Limits outside library result range: " + name);
        return this.device(spec.Role).read(spec.Command, argument,
            { ...options, label: name, item: spec.Method, unit: spec.Unit });
    },
    async sequence(group) {
        const results = [];
        for (const request of recipe(group)) results.push(await __ateQueue.submit(request));
        return Object.freeze(results);
    }
});
