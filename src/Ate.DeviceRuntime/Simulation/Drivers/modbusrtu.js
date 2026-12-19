function crc16(bytes) {
    let crc = 0xffff;
    for (const value of bytes) {
        crc ^= value;
        for (let i = 0; i < 8; i++) crc = (crc >>> 1) ^ (crc & 1 ? 0xa001 : 0);
    }
    return crc;
}

function decode(bytes, unit, count) {
    if (bytes[0] !== unit || bytes[1] !== 3 || bytes[2] !== 2 * count || bytes.length !== 3 + 2 * count)
        throw new Error("Unexpected Modbus response");
    const registers = [];
    for (let i = 0; i < count; i++)
        registers.push((bytes[3 + 2 * i] << 8) | bytes[4 + 2 * i]);
    return {first: registers[0], registers};
}

module.exports = {
    readHoldingRegisters({unit, address, count}) {
        const request = [unit, 3, 0, address, 0, count];
        const crc = crc16(request);
        const frame = transport.exchange([...request, crc & 255, crc >>> 8], 5 + 2 * count);
        if (crc16(frame) !== 0) throw new Error("Bad RTU CRC");
        return decode(frame.slice(0, -2), unit, count);
    }
};
