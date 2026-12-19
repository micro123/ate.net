module.exports = {
    readDataFrame({identifier, offset}) {
        // Local simulator envelope only. It requests one frame from the virtual receive queue.
        const frame = transport.exchange([identifier >>> 8, identifier & 255, 8], 11);
        if (frame[2] !== 8 || frame.length !== 11 || (frame[0] << 8 | frame[1]) !== identifier)
            throw new Error("Unexpected CAN identifier or length");
        const data = frame.slice(3);
        return {value: data[offset], identifier, data};
    }
};
