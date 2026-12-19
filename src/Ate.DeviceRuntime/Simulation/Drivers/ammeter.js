module.exports = {
    measureCurrent() {
        return {current: Number(scpi.query("MEAS:CURR?"))};
    }
};
