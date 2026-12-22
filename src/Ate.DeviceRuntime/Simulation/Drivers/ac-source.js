module.exports = {
    setVoltage({voltage}) {
        scpi.command("VOLT " + voltage);
        return {};
    },
    setFrequency({frequency}) {
        scpi.command("FREQ " + frequency);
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
        const [voltage, frequency, enabled] = scpi.query("READ:AC?").split(",");
        return {voltage: Number(voltage), frequency: Number(frequency), enabled: enabled === "1"};
    }
};
