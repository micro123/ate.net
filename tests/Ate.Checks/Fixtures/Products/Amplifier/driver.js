// Exact-bin two-channel reference with coherent interference at bins 11 and 17.
const cfg = require("fixture.json");
const bay = ate.variables.stationIndex - 1;
const degraded = ate.serial.includes("-OUT-");
let frequency = 0;

function oscillator(command, tone) {
    if (command !== "set" || !cfg.tones.includes(tone)) throw Error("Unsupported test tone");
    return frequency = tone;
}

function capture(command, tone, station, route) {
    if (command !== "sample" || frequency !== tone) throw Error("Frequency unlocked");
    const left = route.Channel === "L";
    if (ate.serial.includes("-ERR-") && !left && tone === 1000) throw Error("AUDIO_CLOCK_LOST");
    const gain = 10 + 0.02 * bay + 0.04 * (cfg.revision - 1);
    const factor = cfg.response[cfg.tones.indexOf(tone)] * (degraded && tone === 4000 ? 0.7 : 1);
    const amplitude = cfg.inputPeak * gain * factor * (left ? 1 : degraded ? 0.72 : 0.987);
    const phase = (left ? -15 : 10) * Math.PI / 180;
    const distortion = degraded ? 8 : 1;
    const noise = degraded ? 12 : 1;
    const samples = Array.from({length:cfg.samples}, (_, i) => {
        const x = i * 2 * Math.PI / cfg.sampleHz;
        const y = x * frequency;
        return 0.002 + amplitude * (Math.cos(y + phase)
            + distortion * (0.003 * Math.cos(2*y) + 0.004 * Math.cos(3*y))
            + noise * (0.0008 * Math.cos(1375*x) + 0.0006 * Math.sin(2125*x)));
    });
    return ate.waveform(cfg.inputPeak, samples, 1 / cfg.sampleHz, "STEREO");
}

function analyzer(command, hz) {
    // The items interpreter derives all metrics from the preceding acquisition, never from the model.
    if (command !== "analyze" || hz !== frequency) throw Error("No current acquisition");
    return hz;
}
