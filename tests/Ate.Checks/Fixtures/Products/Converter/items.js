let inputVoltage, outputVoltage, outputCurrent;
ate.item("input", ({raw}) => inputVoltage = raw);
ate.item("load", ({raw}) => outputCurrent = raw);
ate.item("output", ({raw}) => outputVoltage = raw);
ate.item("efficiency", ({raw}) => {
    if (!(raw > 0 && inputVoltage > 0)) throw Error("Zero input power");
    return 100 * (outputCurrent * outputVoltage) / (inputVoltage * raw);
});
ate.item("rise90", ({waveform, raw}) => {
    const index = waveform.samples.findIndex(v => v >= raw * 0.9);
    if (index < 0) throw Error("No rising edge");
    return index * waveform.period * 1000;
});
ate.item("millivolts", ({waveform}) =>
    (Math.max(...waveform.samples) - Math.min(...waveform.samples)) * 1000);
