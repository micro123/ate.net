const zeros = [], factors = [];
ate.item("zero", ({raw,argument}) => zeros[argument] = raw);
ate.item("span", ({raw,argument}) => {
    const delta = raw - zeros[argument];
    if (!(delta > 0)) throw Error("Invalid two-point calibration");
    factors[argument] = 100 / delta;
    return delta;
});
function calibrated({raw,argument}) {
    return (raw - zeros[argument]) * factors[argument];
}
ate.item("linearity", reading => calibrated(reading) - 50);
ate.item("temperature", calibrated);
ate.item("time63", ({waveform,raw}) => {
    const level = raw - (raw - waveform.samples[0]) * Math.exp(-1);
    const index = waveform.samples.findIndex(v => v >= level - 1e-10);
    if (index < 0) throw Error("Thermal response missing");
    return 1000 * waveform.period * index;
});
