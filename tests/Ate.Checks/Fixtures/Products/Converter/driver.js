// Four independent DC converters, each with a supply, load, meters and scope.
const cfg = require("fixture.json");
const bay = ate.variables.stationIndex - 1;
const degraded = ate.serial.includes("-OUT-");
let vin = 0, load = 0;

function supply(command, voltage) {
    if (command !== "set" || !cfg.inputs.includes(voltage)) throw Error("Invalid DC input");
    vin = voltage;
    return vin;
}

function sink(command, current) {
    if (command !== "set" || !vin || (current && !cfg.loads.includes(current))) throw Error("Invalid load");
    load = current;
    return load;
}

function outputVoltage(dut) {
    const r = dut.resistance + (degraded ? 0.12 : 0);
    return dut.nominal + 0.004 * (vin - 12) + 0.002 * bay + (cfg.revision - 1) * 0.01 - r * load;
}

function monitor(command, _, station, route, dut) {
    if (ate.serial.includes("-ERR-")) throw Error("DC_SENSE_OPEN");
    const v = outputVoltage(dut);
    if (command === "voltage") return v;
    if (command !== "current" || !vin) throw Error("No DC input");
    const losses = 0.1 + 0.004 * (vin - 9) + 0.085 * load ** 2 + 0.02 * load + (degraded ? 0.8 : 0);
    return (v * load + losses) / vin;
}

function scope(command, _, station, route, dut) {
    const v = outputVoltage(dut);
    if (command === "start") {
        const tau = (degraded ? 3.8 : 1.4) + 0.03 * bay;
        const samples = Array.from({length:256}, (_, i) => v * (1 - Math.exp(-0.05 * i / tau)));
        return ate.waveform(v, samples, 0.00005, "START");
    }
    if (command !== "ripple") throw Error("Unknown scope trigger");
    const peak = 0.012 + 0.002 * load + (vin - 9) / 3000 + (degraded ? 0.03 : 0);
    const samples = Array.from({length:128}, (_, i) =>
        v + peak * Math.cos(2 * Math.PI * i * cfg.rippleHz / cfg.sampleHz));
    return ate.waveform(v, samples, 1 / cfg.sampleHz, "RIPPLE");
}
