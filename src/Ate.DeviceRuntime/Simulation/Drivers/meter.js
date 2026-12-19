module.exports = {
    measureVoltage() {
        return {voltage: scpi.queryNumber("MEAS:VOLT?")};
    },
    measureCurrent() {
        return {current: scpi.queryNumber("MEAS:CURR?")};
    }
};
