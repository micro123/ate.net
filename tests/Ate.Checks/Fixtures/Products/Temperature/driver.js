// A virtual bath drives four ADC channels. Each transfer has a CRC-8 check.
const cfg = require("fixture.json");
const degraded = ate.serial.includes("-OUT-");
const bay = ate.variables.stationIndex - 1;
let bathC;

function crc8(bytes) {
    let crc = 0;
    for (const byte of bytes) {
        crc ^= byte;
        for (let bit = 0; bit < 8; ++bit)
            crc = ((crc << 1) ^ ((crc & 128) ? 7 : 0)) & 255;
    }
    return crc;
}

function link(command) {
    if (command !== "identify") throw Error("Serial request invalid");
    return crc8([0x54, 0x34, 0x01]);
}

function bath(command, setpoint) {
    if (command !== "set") throw Error("Invalid bath mode");
    return bathC = setpoint;
}

function adc(command, channel) {
    if (command !== "read" || bathC === undefined || !cfg.countsPerC[channel]) throw Error("Invalid channel");
    const bow = degraded && channel === 1 ? 0.85 : (channel - 1) * 0.04 + 0.01 * bay;
    const sensed = bathC + bow * (1 - ((bathC - 50) / 50) ** 2);
    const counts = cfg.zero[channel] + bay + 3 * (cfg.revision - 1) + cfg.countsPerC[channel] * sensed;
    const code = Math.round(counts);
    const packet = [channel, code >> 8, code & 255];
    const crc = crc8(packet);
    if (ate.serial.includes("-ERR-") && channel === 2 && bathC === 50) packet[2] ^= 1;
    if (crc !== crc8(packet)) throw Error("TEMP_CRC_MISMATCH");
    return (packet[1] << 8) | packet[2];
}

function stepResponse(command, channel) {
    if (command !== "step" || !cfg.timeMs[channel]) throw Error("Invalid step");
    const tau = degraded && channel === 3 ? 82 : cfg.timeMs[channel] + bay;
    const samples = Array.from({length:128}, (_, i) => 70 - 50 * Math.exp(-2 * i / tau));
    return ate.waveform(70, samples, 0.002, "THERMAL");
}
