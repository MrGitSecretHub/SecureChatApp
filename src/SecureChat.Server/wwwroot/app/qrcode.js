// ??????????? QR-????? (byte mode, ????????? Q) ??? ??????? ????????????.
// ?????? ??????? ????????? ?? ?????????? ISO/IEC 18004 ? ????????? ZXing/ML Kit.

const ECC_CODEWORDS_PER_BLOCK = {
  1: [-1,7,10,15,20,26,18,20,24,30,18,20,24,26,30,22,24,28,30,28,28,28,28,30,30,26,28,30,30,30,30,30,30,30,30,30,30,30,30,30,30],
  0: [-1,10,16,26,18,24,16,18,22,22,26,30,22,22,24,24,28,28,26,26,26,26,28,28,28,28,28,28,28,28,28,28,28,28,28,28,28,28,28,28,28],
  3: [-1,13,22,18,26,18,24,18,22,20,24,28,26,24,20,30,24,28,28,26,30,28,30,30,30,30,28,30,30,30,30,30,30,30,30,30,30,30,30,30,30],
  2: [-1,17,28,22,16,22,28,26,26,24,28,24,28,22,24,24,30,28,28,26,28,30,24,30,30,30,30,30,30,30,30,30,30,30,30,30,30,30,30,30,30],
};
const NUM_ERROR_CORRECTION_BLOCKS = {
  1: [-1,1,1,1,1,1,2,2,2,2,4,4,4,4,4,6,6,6,6,7,8,8,9,9,10,12,12,12,13,14,15,16,17,18,19,19,20,21,22,24,25],
  0: [-1,1,1,1,2,2,4,4,4,5,5,5,8,9,9,10,10,11,13,14,16,17,17,18,20,21,23,25,26,28,29,31,33,35,37,38,40,43,45,47,49],
  3: [-1,1,1,2,2,4,4,6,6,8,8,8,10,12,16,12,17,16,18,21,20,23,23,25,27,29,34,34,35,38,40,43,45,48,51,53,56,59,62,65,68],
  2: [-1,1,1,2,4,4,4,5,6,8,8,11,11,16,16,18,16,19,21,25,25,25,34,30,32,35,37,40,42,45,48,51,54,57,60,63,66,70,74,77,81],
};
const ECL_FORMAT = { L: 1, M: 0, Q: 3, H: 2 };

function qrRawDataModules(ver) {
  let result = (16 * ver + 128) * ver + 64;
  if (ver >= 2) {
    const numAlign = Math.floor(ver / 7) + 2;
    result -= (25 * numAlign - 10) * numAlign - 55;
    if (ver >= 7) result -= 36;
  }
  return result;
}

function qrNumDataCodewords(ver, eclBits) {
  return Math.floor(qrRawDataModules(ver) / 8) -
    ECC_CODEWORDS_PER_BLOCK[eclBits][ver] * NUM_ERROR_CORRECTION_BLOCKS[eclBits][ver];
}

function qrAlignmentPositions(ver) {
  if (ver === 1) return [];
  const numAlign = Math.floor(ver / 7) + 2;
  const step = ver === 32 ? 26 : Math.ceil((ver * 4 + 4) / (numAlign * 2 - 2)) * 2;
  const result = [6];
  for (let pos = ver * 4 + 10; result.length < numAlign; pos -= step) {
    result.splice(1, 0, pos);
  }
  return result;
}

function qrBit(value, index) {
  return ((value >>> index) & 1) !== 0;
}

function qrRsMultiply(x, y) {
  let z = 0;
  for (let i = 7; i >= 0; i -= 1) {
    z = ((z << 1) ^ ((z >>> 7) * 0x11d)) & 0xff;
    z ^= ((y >>> i) & 1) * x;
  }
  return z & 0xff;
}

function qrRsDivisor(degree) {
  const result = new Uint8Array(degree);
  result[degree - 1] = 1;
  let root = 1;
  for (let i = 0; i < degree; i += 1) {
    for (let j = 0; j < degree; j += 1) {
      result[j] = qrRsMultiply(result[j], root);
      if (j + 1 < degree) result[j] ^= result[j + 1];
    }
    root = qrRsMultiply(root, 0x02);
  }
  return result;
}

function qrRsRemainder(data, divisor) {
  const result = new Uint8Array(divisor.length);
  for (const b of data) {
    const factor = b ^ result[0];
    result.copyWithin(0, 1);
    result[result.length - 1] = 0;
    for (let i = 0; i < divisor.length; i += 1) {
      result[i] ^= qrRsMultiply(divisor[i], factor);
    }
  }
  return result;
}

function qrAddEccAndInterleave(data, ver, eclBits) {
  const numBlocks = NUM_ERROR_CORRECTION_BLOCKS[eclBits][ver];
  const blockEccLen = ECC_CODEWORDS_PER_BLOCK[eclBits][ver];
  const rawCodewords = Math.floor(qrRawDataModules(ver) / 8);
  const numShortBlocks = numBlocks - (rawCodewords % numBlocks);
  const shortBlockLen = Math.floor(rawCodewords / numBlocks);
  const blocks = [];
  const rsDiv = qrRsDivisor(blockEccLen);
  for (let i = 0, k = 0; i < numBlocks; i += 1) {
    const datLen = shortBlockLen - blockEccLen + (i < numShortBlocks ? 0 : 1);
    const dat = Array.from(data.slice(k, k + datLen));
    k += datLen;
    const ecc = qrRsRemainder(dat, rsDiv);
    if (i < numShortBlocks) dat.push(0);
    blocks.push(dat.concat(Array.from(ecc)));
  }
  const result = [];
  for (let i = 0; i < blocks[0].length; i += 1) {
    for (let j = 0; j < blocks.length; j += 1) {
      if (i !== shortBlockLen - blockEccLen || j >= numShortBlocks) {
        result.push(blocks[j][i]);
      }
    }
  }
  return result;
}

function qrEncodeDataCodewords(bytes, ver, eclBits) {
  const bits = [];
  const pushBits = (value, length) => {
    for (let i = length - 1; i >= 0; i -= 1) bits.push((value >>> i) & 1);
  };
  pushBits(0x4, 4); // byte mode
  pushBits(bytes.length, ver <= 9 ? 8 : 16);
  for (const b of bytes) pushBits(b, 8);
  const capacityBits = qrNumDataCodewords(ver, eclBits) * 8;
  const terminator = Math.min(4, capacityBits - bits.length);
  for (let i = 0; i < terminator; i += 1) bits.push(0);
  while (bits.length % 8 !== 0) bits.push(0);
  const bytesOut = [];
  for (let i = 0; i < bits.length; i += 8) {
    let value = 0;
    for (let j = 0; j < 8; j += 1) value = (value << 1) | bits[i + j];
    bytesOut.push(value);
  }
  let pad = 0xec;
  while (bytesOut.length * 8 < capacityBits) {
    bytesOut.push(pad);
    pad = pad === 0xec ? 0x11 : 0xec;
  }
  return bytesOut;
}

export function qrEncode(text, eclName = 'Q', forcedMask = null) {
  const eclBits = ECL_FORMAT[eclName] ?? ECL_FORMAT.Q;
  const bytes = new TextEncoder().encode(String(text || ''));
  let ver = 1;
  for (; ver <= 40; ver += 1) {
    const countBits = ver <= 9 ? 8 : 16;
    const capacityBytes = Math.floor((qrNumDataCodewords(ver, eclBits) * 8 - 4 - countBits) / 8);
    if (bytes.length <= capacityBytes && bytes.length < (1 << countBits)) break;
  }
  if (ver > 40) throw new Error('QR payload is too long.');

  const data = qrEncodeDataCodewords(bytes, ver, eclBits);
  const allCodewords = qrAddEccAndInterleave(data, ver, eclBits);
  const size = ver * 4 + 17;
  const modules = Array.from({ length: size }, () => new Array(size).fill(false));
  const isFunction = Array.from({ length: size }, () => new Array(size).fill(false));

  const setFunction = (x, y, dark) => {
    if (x < 0 || y < 0 || x >= size || y >= size) return;
    modules[y][x] = !!dark;
    isFunction[y][x] = true;
  };
  const drawFinder = (cx, cy) => {
    for (let dy = -4; dy <= 4; dy += 1) {
      for (let dx = -4; dx <= 4; dx += 1) {
        const dist = Math.max(Math.abs(dx), Math.abs(dy));
        setFunction(cx + dx, cy + dy, dist !== 2 && dist !== 4);
      }
    }
  };
  for (let i = 0; i < size; i += 1) {
    setFunction(6, i, i % 2 === 0);
    setFunction(i, 6, i % 2 === 0);
  }
  drawFinder(3, 3);
  drawFinder(size - 4, 3);
  drawFinder(3, size - 4);
  const align = qrAlignmentPositions(ver);
  for (let i = 0; i < align.length; i += 1) {
    for (let j = 0; j < align.length; j += 1) {
      if ((i === 0 && j === 0) || (i === 0 && j === align.length - 1) ||
          (i === align.length - 1 && j === 0)) continue;
      for (let dy = -2; dy <= 2; dy += 1) {
        for (let dx = -2; dx <= 2; dx += 1) {
          setFunction(align[i] + dx, align[j] + dy, Math.max(Math.abs(dx), Math.abs(dy)) !== 1);
        }
      }
    }
  }
  const drawFormatBits = (mask) => {
    const dataBits = (eclBits << 3) | mask;
    let rem = dataBits;
    for (let i = 0; i < 10; i += 1) rem = (rem << 1) ^ ((rem >>> 9) * 0x537);
    const bits = ((dataBits << 10) | rem) ^ 0x5412;
    for (let i = 0; i <= 5; i += 1) setFunction(8, i, qrBit(bits, i));
    setFunction(8, 7, qrBit(bits, 6));
    setFunction(8, 8, qrBit(bits, 7));
    setFunction(7, 8, qrBit(bits, 8));
    for (let i = 9; i < 15; i += 1) setFunction(14 - i, 8, qrBit(bits, i));
    for (let i = 0; i < 8; i += 1) setFunction(size - 1 - i, 8, qrBit(bits, i));
    for (let i = 8; i < 15; i += 1) setFunction(8, size - 15 + i, qrBit(bits, i));
    setFunction(8, size - 8, true);
  };
  drawFormatBits(0);
  if (ver >= 7) {
    let rem = ver;
    for (let i = 0; i < 12; i += 1) rem = (rem << 1) ^ ((rem >>> 11) * 0x1f25);
    const bits = (ver << 12) | rem;
    for (let i = 0; i < 18; i += 1) {
      const bit = qrBit(bits, i);
      const a = size - 11 + (i % 3);
      const b = Math.floor(i / 3);
      setFunction(a, b, bit);
      setFunction(b, a, bit);
    }
  }

  const bitstream = [];
  for (const b of allCodewords) {
    for (let i = 7; i >= 0; i -= 1) bitstream.push((b >>> i) & 1);
  }
  let bitIndex = 0;
  for (let right = size - 1; right >= 1; right -= 2) {
    if (right === 6) right = 5;
    for (let vert = 0; vert < size; vert += 1) {
      const upward = ((right + 1) & 2) === 0;
      const y = upward ? size - 1 - vert : vert;
      for (let j = 0; j < 2; j += 1) {
        const x = right - j;
        if (!isFunction[y][x]) {
          const dark = bitIndex < bitstream.length ? bitstream[bitIndex] === 1 : false;
          bitIndex += 1;
          const invert = forcedMask !== null ? maskBit(forcedMask, x, y) : false;
          modules[y][x] = dark !== invert;
        }
      }
    }
  }

  const mask = forcedMask !== null ? forcedMask : 0;
  if (forcedMask === null) {
    // ????? 0 ?????? ???????; ????????? ?? ? ??????.
    for (let y = 0; y < size; y += 1) {
      for (let x = 0; x < size; x += 1) {
        if (!isFunction[y][x] && maskBit(0, x, y)) modules[y][x] = !modules[y][x];
      }
    }
  } else {
    // ???? forcedMask ???????, ?????? ??? ????????????? ? ????? ????.
  }
  drawFormatBits(mask);
  return { size, version: ver, ecl: eclName, mask, modules };
}

function maskBit(mask, x, y) {
  switch (mask) {
    case 0: return (x + y) % 2 === 0;
    case 1: return y % 2 === 0;
    case 2: return x % 3 === 0;
    case 3: return (x + y) % 3 === 0;
    case 4: return (Math.floor(x / 3) + Math.floor(y / 2)) % 2 === 0;
    case 5: return ((x * y) % 2) + ((x * y) % 3) === 0;
    case 6: return (((x * y) % 2) + ((x * y) % 3)) % 2 === 0;
    case 7: return (((x + y) % 2) + ((x * y) % 3)) % 2 === 0;
    default: return false;
  }
}

export function renderQrToCanvas(canvas, text, options = {}) {
  if (!canvas) return null;
  const quiet = options.quiet ?? 4;
  const scale = options.scale ?? 6;
  const qr = qrEncode(text, options.ecl || 'Q');
  const full = qr.size + quiet * 2;
  const pixels = full * scale;
  canvas.width = pixels;
  canvas.height = pixels;
  const ctx = canvas.getContext('2d');
  if (!ctx) return qr;
  ctx.fillStyle = '#ffffff';
  ctx.fillRect(0, 0, pixels, pixels);
  ctx.fillStyle = '#000000';
  for (let y = 0; y < qr.size; y += 1) {
    for (let x = 0; x < qr.size; x += 1) {
      if (qr.modules[y][x]) {
        ctx.fillRect((x + quiet) * scale, (y + quiet) * scale, scale, scale);
      }
    }
  }
  return qr;
}
