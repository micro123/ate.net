module.exports = {
    readSensor({channel}) {
        const frame = transport.exchange([0xa5, 0x10, channel, 0xa5 ^ 0x10 ^ channel], 6);
        if (frame[0] !== 0x5a || frame[1] !== 0x10 || frame[2] !== channel ||
            frame.reduce((a, b) => a ^ b, 0) !== 0) throw new Error("Unexpected sensor frame");
        return {voltage: ((frame[3] << 8) | frame[4]) / 1000};
    }
};
