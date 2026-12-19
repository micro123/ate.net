module.exports = {
    capture({channel, timebase, coupling}) {
        const line = scpi.query("WAV:DATA? " + [channel, timebase.count, timebase.interval, coupling].join(","));
        const [source, count, interval, mode, ...samples] = line.split(",");
        if (source !== channel || +count !== timebase.count || +interval !== timebase.interval ||
            mode !== coupling || samples.length !== timebase.count)
            throw new Error("Unexpected waveform header");
        return {samples: samples.map(Number)};
    }
};
