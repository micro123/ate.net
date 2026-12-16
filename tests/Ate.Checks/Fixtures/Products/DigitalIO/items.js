const expected = require("fixture.json").outputToInput;
ate.item("decode", ({raw}) => expected.reduce((word, pin, bit) =>
    word + (((raw >> pin) & 1) << bit), 0));
ate.item("delay", ({raw,waveform}) => {
    const first = waveform.samples.indexOf(1);
    if (first < raw) throw Error("Missing or premature edge");
    return (first - raw) * waveform.period * 1e6;
});
ate.item("debounce", ({raw,waveform}) => {
    // Accept the first sample of a stable three-sample contact state.
    const v = waveform.samples;
    for (let i = 2; i < v.length; ++i)
        if (v[i] === raw && v[i - 1] === raw && v[i - 2] === raw)
            return (i - 2) * waveform.period * 1000;
    throw Error("No stable contact");
});
