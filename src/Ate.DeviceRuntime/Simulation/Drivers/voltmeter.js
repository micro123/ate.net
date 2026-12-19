module.exports = {
    measureVoltage() {
        return {voltage: Number(scpi.query("MEAS:VOLT?"))};
    }
};
