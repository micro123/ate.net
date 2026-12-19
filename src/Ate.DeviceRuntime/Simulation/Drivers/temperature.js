function crc16(bytes) {
    let crc = 0xffff;
    for (const value of bytes) {
        crc ^= value;
        for (let bit = 0; bit < 8; bit++)
            crc = (crc & 1) ? ((crc >>> 1) ^ 0xa001) : (crc >>> 1);
    }
    return crc;
}

module.exports = {
    readTemperature() {
        const data = [1, 3, 0, 0, 0, 1];
        const crc = crc16(data);
        const frame = transport.exchange([...data, crc & 255, crc >>> 8], 7);
        if (frame.length !== 7 || frame[0] !== 1 || frame[1] !== 3 || frame[2] !== 2 ||
            crc16(frame.slice(0, 5)) !== (frame[5] | (frame[6] << 8)))
            throw new Error("Invalid temperature frame or CRC");
        const raw = (frame[3] << 8) | frame[4];
        return {temperature: (raw >= 32768 ? raw - 65536 : raw) / 10};
    }
};
