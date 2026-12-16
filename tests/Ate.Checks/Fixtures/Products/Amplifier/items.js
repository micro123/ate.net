// Project the captured samples onto the fundamental and harmonics.
// Cache per-station measurements only for the current virtual product.
const channels = {L:{}, R:{}};
function project(wave, hz) {
    let c = 0, s = 0;
    const omega = 2 * Math.PI * hz * wave.period;
    for (let n = 0; n < wave.samples.length; ++n) {
        c += wave.samples[n] * Math.cos(n * omega);
        s -= wave.samples[n] * Math.sin(n * omega);
    }
    return {peak:2*Math.hypot(c,s)/wave.samples.length, phase:Math.atan2(s,c)*180/Math.PI};
}
function acquire(channel, {raw, argument:hz, waveform:wave}) {
    const fundamental = project(wave, hz);
    const result = {gain:20 * Math.log10(fundamental.peak / raw), phase:fundamental.phase};
    channels[channel][hz] = result;
    if (hz === 1000) {
        const harmonics = Math.hypot(project(wave, 2*hz).peak, project(wave, 3*hz).peak);
        const v = wave.samples;
        const dc = v.reduce((total,x) => total + x, 0) / v.length;
        const power = v.reduce((total,x) => total + (x-dc) ** 2, 0) / v.length;
        const remainder = 2 * power - fundamental.peak ** 2 - harmonics ** 2;
        if (!(remainder > 0)) throw Error("No noise reference");
        result.thd = 100 * harmonics / fundamental.peak;
        result.snr = 10 * Math.log10(fundamental.peak ** 2 / remainder);
    }
    return result.gain;
}
for (const side of ["L","R"]) {
    const data = channels[side];
    ate.item("gain" + side, reading => acquire(side, reading));
    ate.item("thd" + side, () => data[1000].thd);
    ate.item("snr" + side, () => data[1000].snr);
    ate.item("response" + side, () =>
        Math.max(Math.abs(data[250].gain-data[1000].gain), Math.abs(data[4000].gain-data[1000].gain)));
}
ate.item("balance", ({raw}) => Math.abs(channels.L[raw].gain - channels.R[raw].gain));
ate.item("phase", ({raw}) => channels.R[raw].phase - channels.L[raw].phase);
