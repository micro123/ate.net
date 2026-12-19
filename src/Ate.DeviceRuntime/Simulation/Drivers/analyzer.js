module.exports = {
    measurePower() {
        const [voltage, current, watts] = scpi.query("MEAS:POW?").split(",").map(Number);
        return {reading: {voltage, current, watts}};
    }
};
