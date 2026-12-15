const __ateCommon = Object.freeze({
    version: __ateConfig.version,
    station: __ateConfig.station,
    serial: __ateConfig.serial,
    variables: Object.freeze(__ateConfig.variables),
    waveform(value, samples, period, clock, firstSample = 0) {
        if (!Number.isFinite(value) || !Array.isArray(samples) || samples.length < 2 || samples.length > 1024 ||
            !samples.every(Number.isFinite) || !(period > 0) || !Number.isFinite(period)) {
            throw new Error("Invalid SDK waveform");
        }
        const result = { value, samples: Object.freeze(samples.slice()), period };
        if (clock !== undefined) {
            if (typeof clock !== "string" || !clock || !Number.isInteger(firstSample) || firstSample < 0)
                throw new Error("Invalid sampling clock");
            result.clock = clock;
            result.firstSample = firstSample;
        } else if (firstSample !== 0) throw new Error("Missing sampling clock");
        return Object.freeze(result);
    }
});
