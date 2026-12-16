// Only simulated signals. The output register persists until the next write on this station.
const cfg = require("fixture.json");
const bay = ate.variables.stationIndex - 1;
const degraded = ate.serial.includes("-OUT-");
let latch = 0;

function port(command, word) {
    if (command === "write" && Number.isInteger(word) && word >= 0 && word <= 255) return latch = word;
    if (command !== "sample") throw Error("Bad IO transaction");
    if (ate.serial.includes("-ERR-") && latch === 4) throw Error("DIO_LINK_LOSS");
    const wires = cfg.outputToInput.slice();
    if (degraded) [wires[3],wires[5]] = [wires[5],wires[3]];
    let pins = 0;
    for (let i = 0; i < 8; ++i)
        if (latch & (1 << i)) pins |= 1 << wires[i];
    return pins;
}

function logicAnalyzer(command, line) {
    if (command !== "edge" || line > 7 || line < 0) throw Error("Unknown IO trigger");
    const delay = 15 + line + bay + cfg.revision - 1 + (degraded && line === 6 ? 28 : 0);
    // Reference edge at sample four, channel sampled every 0.5 microseconds.
    const samples = Array.from({length:96}, (_, n) => n >= 4 + delay ? 1 : 0);
    return ate.waveform(4, samples, 0.0000005, "EDGE");
}

let energized = false;
function coil(command) {
    if (command !== (energized ? "release" : "make")) throw Error("Invalid relay order");
    energized = !energized;
    const tick = (energized ? 24 : 15) + bay + (degraded && energized ? 32 : 0);
    const samples = Array.from({length:96}, (_, i) =>
        Number((i === tick - 2 || i >= tick) ? energized : !energized));
    return ate.waveform(Number(energized), samples, 0.00025, "CONTACT");
}
