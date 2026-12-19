module.exports = {
    setVoltage({voltage}) {
        scpi.command("VOLT " + voltage);
        return {};
    },
    enableOutput() {
        scpi.command("OUTP ON");
        return {};
    },
    disableOutput() {
        scpi.command("OUTP OFF");
        return {};
    },
    readback() {
        const voltage = scpi.queryNumber("MEAS:VOLT?");
        const enabled = scpi.queryNumber("OUTP?") === 1;
        return {reading: {voltage, enabled}};
    }
};
