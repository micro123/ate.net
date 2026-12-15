const __ateCommon = Object.freeze({
    version: __ateConfig.version,
    station: __ateConfig.station,
    serial: __ateConfig.serial,
    variables: Object.freeze(__ateConfig.variables),
    waveform(value, samples, period) {
        if (!Number.isFinite(value) || !Array.isArray(samples) || samples.length < 2 || samples.length > 1024 ||
            !samples.every(Number.isFinite) || !(period > 0) || !Number.isFinite(period)) {
            throw new Error("Invalid SDK waveform");
        }
        return Object.freeze({ value, samples: Object.freeze(samples.slice()), period });
    }
});
