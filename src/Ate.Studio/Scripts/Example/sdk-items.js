ate.item("peakToPeak", async ({ waveform }) => {
    if (!waveform) throw new Error("Expected oscilloscope samples");
    const samples = waveform.samples;
    return Math.max(...samples) - Math.min(...samples);
});
