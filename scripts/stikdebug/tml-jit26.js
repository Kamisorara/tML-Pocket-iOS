// StikDebug one-shot JIT arena script for tML Pocket iOS.
// The app raises brk #0xf00d; this script allocates the RX arena, blesses
// every 16 KiB page, returns it in x0, and detaches on the second call.
//
// Assign this script to com.ral.tmlpocketios in StikDebug.
"use strict";

const BRK = "a0013ed4";   // brk #0xf00d, little-endian
const PAGE = 0x4000n;     // 16 KiB
const MAX_STOPS = 256;
const MAX_SAFE = 2n ** 53n;

function fail(what) {
    throw new Error("tml-jit26: " + what);
}

function command(packet) {
    const reply = send_command(packet);
    if (typeof reply !== "string" || reply === "") fail(packet + ": no reply from debugserver");
    return reply;
}

function expectOK(packet, what) {
    const reply = command(packet);
    if (reply !== "OK") fail(what + ": debugserver replied " + reply.slice(0, 64));
}

function leHex(value) {
    let out = "";
    for (let i = 0n; i < 8n; i++) {
        out += ((value >> (8n * i)) & 0xffn).toString(16).padStart(2, "0");
    }
    return out;
}

function fromLeHex(field) {
    let value = 0n;
    for (let i = 7; i >= 0; i--) {
        value = (value << 8n) | BigInt(parseInt(field.substr(2 * i, 2), 16));
    }
    return value;
}

function toNumber(value, what) {
    if (value >= MAX_SAFE) fail(what + " 0x" + value.toString(16) + " is not below 2^53");
    return Number(value);
}

// Apple debugserver stop replies number x0/x1/x16/pc as 00/01/10/20. All
// register fields are eight little-endian bytes.
function parseStop(reply) {
    if (reply[0] === "W" || reply[0] === "X") fail("the target exited: " + reply.slice(0, 64));
    if (reply[0] !== "T") fail("unexpected stop reply: " + reply.slice(0, 128));
    const thread = /thread:([0-9a-fA-F]+);/.exec(reply);
    if (!thread) fail("stop reply has no thread: " + reply.slice(0, 128));
    const regs = {};
    const field = /(?:^T[0-9a-fA-F]{2}|;)([0-9a-fA-F]{2}):([0-9a-fA-F]{16})(?=;)/g;
    for (let match; (match = field.exec(reply)) !== null;) {
        regs[match[1].toLowerCase()] = fromLeHex(match[2]);
    }
    for (const register of ["00", "01", "10", "20"]) {
        if (!(register in regs)) fail("stop reply has no register " + register + ": " + reply.slice(0, 128));
    }
    return {
        thread: BigInt("0x" + thread[1]).toString(16),
        x0: regs["00"], x1: regs["01"], x16: regs["10"], pc: regs["20"]
    };
}

const pid = get_pid();
log("tml-jit26: session pid = " + pid + " (com.ral.tmlpocketios)");
const attach = command("vAttach;" + pid.toString(16));
if (attach[0] === "E") fail("vAttach to pid " + pid + " failed: " + attach.slice(0, 64));
log("tml-jit26: attached; waiting for the one-shot prepare brk");

let prepares = 0;
for (let stop = 1; ; stop++) {
    if (stop > MAX_STOPS) fail("no detach after " + MAX_STOPS + " stops");
    const reply = command("c");
    const state = parseStop(reply);
    const instruction = command("m" + state.pc.toString(16) + ",4");
    if (instruction.toLowerCase() !== BRK) {
        // CoreCLR and normal native code use SIGSEGV/SIGBUS as first-class
        // signals. Never swallow them; re-deliver and keep serving.
        const signal = /^T([0-9a-fA-F]{2})/.exec(reply);
        const signalNumber = signal ? signal[1] : null;
        log("tml-jit26: signal stop (sig 0x" + (signalNumber || "??") + ", pc 0x" +
            state.pc.toString(16) + ") - re-delivering");
        if (signalNumber && state.thread) {
            send_command("vCont;S" + signalNumber + ":" + state.thread);
        }
        continue;
    }

    expectOK("P20=" + leHex(state.pc + 4n) + ";thread:" + state.thread + ";", "skipping the brk");

    if (state.x16 === 1n) {
        if (prepares !== 0) fail("the app requested more than one prepare");
        if (state.x0 !== 0n) fail("prepare expected x0=NULL, got 0x" + state.x0.toString(16));
        if (state.x1 === 0n || (state.x1 & (PAGE - 1n)) !== 0n) {
            fail("invalid arena request 0x" + state.x1.toString(16));
        }
        const allocation = command("_M" + state.x1.toString(16) + ",rx");
        if (allocation[0] === "E" || !/^[0-9a-fA-F]+$/.test(allocation)) {
            fail("allocating 0x" + state.x1.toString(16) + " bytes RX: " + allocation.slice(0, 64));
        }
        const arena = BigInt("0x" + allocation);
        const total = toNumber(state.x1 / PAGE, "page count");
        log("tml-jit26: arena at 0x" + arena.toString(16) + "; blessing " + total + " pages...");
        for (let offset = 0n; offset < state.x1; offset += PAGE) {
            if (send_command("M" + (arena + offset).toString(16) + ",1:00") !== "OK") {
                fail("unprepared JIT page at offset " + offset);
            }
            const done = Number(offset / PAGE) + 1;
            if (done % 1024 === 0) log("tml-jit26: page sweep " + done + "/" + total);
        }
        expectOK("P0=" + leHex(arena) + ";thread:" + state.thread + ";", "returning the arena");
        prepares++;
        log("tml-jit26: arena prepared; waiting for the detach request");
        continue;
    }

    if (state.x16 === 0n) {
        if (prepares !== 1) fail("detach before exactly one prepare");
        expectOK("D", "detach");
        log("tml-jit26: detached; the blessed pages remain executable and this window can close");
        break;
    }

    fail("unknown arena call x16=0x" + state.x16.toString(16));
}
