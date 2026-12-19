module.exports = {
    setTemperature({target}) {
        scpi.command("TEMP " + target);
        return {};
    },
    startControl() {
        scpi.command("CTRL ON");
        return {};
    },
    stopControl() {
        scpi.command("CTRL OFF");
        return {};
    },
    readTemperature() {
        const [value, state] = scpi.query("READ:TEMP?").split(",");
        return {temperature: Number(value), enabled: state === "1"};
    }
};
