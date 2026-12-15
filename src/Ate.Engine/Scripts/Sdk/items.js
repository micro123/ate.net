const __ateItems = new Map();
const ate = Object.freeze({
    ...__ateCommon,
    item(name, calculate) {
        if (typeof name !== "string" || !name.trim() || name.length > 64 || typeof calculate !== "function" ||
            name === "identity" || __ateItems.has(name)) throw new Error("Invalid or duplicate item " + name);
        __ateItems.set(name, calculate);
    }
});

function __ateCalculate(name, raw, argument, json, period, clock, firstSample) {
    const samples = JSON.parse(json);
    if (__ateItems.has(name)) {
        const waveform = samples ? Object.freeze({ samples: Object.freeze(samples), period, ...(clock ? { clock, firstSample } : {}) }) : null;
        return __ateItems.get(name)(Object.freeze({ raw, argument, waveform }));
    }
    if (name === "identity") return raw;
    if (typeof evaluate === "function") return evaluate(name, raw, argument, samples);
    throw new Error("Unknown SDK item " + name);
}
