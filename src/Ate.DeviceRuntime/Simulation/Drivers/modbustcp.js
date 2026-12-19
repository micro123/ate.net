function decode(bytes, unit, count) {
    if (bytes[0] !== unit || bytes[1] !== 3 || bytes[2] !== 2 * count || bytes.length !== 3 + 2 * count)
        throw new Error("Unexpected Modbus response");
    const registers = [];
    for (let i = 0; i < count; i++)
        registers.push((bytes[3 + 2 * i] << 8) | bytes[4 + 2 * i]);
    return {first: registers[0], registers};
}

let transaction = 0;
module.exports = {
    readHoldingRegisters({unit, address, count}) {
        transaction = transaction % 65535 + 1;
        const request = [transaction >>> 8, transaction & 255, 0, 0, 0, 6, unit, 3, 0, address, 0, count];
        const frame = transport.exchange(request, 9 + 2 * count);
        if (frame[0] !== request[0] || frame[1] !== request[1] || frame[2] || frame[3] ||
            frame[4] || frame[5] !== frame.length - 6) throw new Error("Bad MBAP header");
        return decode(frame.slice(6), unit, count);
    }
};
