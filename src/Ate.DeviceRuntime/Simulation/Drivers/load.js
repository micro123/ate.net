module.exports = {
    setCurrent({current}) {
        scpi.command("CURR " + current);
        return {};
    },
    enableInput() {
        scpi.command("INP ON");
        return {};
    },
    disableInput() {
        scpi.command("INP OFF");
        return {};
    },
    readLoad() {
        const current = scpi.queryNumber("MEAS:CURR?");
        const enabled = scpi.queryNumber("INP?") === 1;
        return {current, enabled};
    }
};
