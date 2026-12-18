// Simulation only. Voltages are in V as defined by power.dc.voltage-source v1.
let setpoint = 0;
let enabled = false;
module.exports = {
    setVoltage({voltage}) {
        if (enabled || voltage < 0 || voltage > 12) throw Error("Invalid simulated setpoint");
        setpoint = voltage;
        return {};
    },
    enableOutput() { enabled = true; return {}; },
    disableOutput() { enabled = false; return {}; },
    readback() {
        return {reading: {voltage: enabled ? setpoint - 0.01 : 0, enabled}};
    },
    verifySafeState() { return !enabled; }
};
