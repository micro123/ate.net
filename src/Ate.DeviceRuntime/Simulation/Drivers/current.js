module.exports = {
    setCurrent({current}) {
        scpi.command("CURR " + current);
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
    readCurrent() {
        const [value, state] = scpi.query("READ:CURR?").split(",");
        return {current: Number(value), enabled: state === "1"};
    }
};
