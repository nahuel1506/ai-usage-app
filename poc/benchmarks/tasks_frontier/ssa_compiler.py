"""Frontier benchmark 3: Optimizing Compiler for a 6-Register Hardware VM (Node.js 24 ESM)."""

from __future__ import annotations

from ..task_spec import NativeTask

_VM_SOURCE: str = r"""/**
 * Deterministic 6-Register Hardware Virtual Machine.
 *
 * DO NOT MODIFY THIS FILE. Evaluation runs compiled bytecode against an
 * independent immutable copy of this VM.
 */

export const REGISTERS = Object.freeze(['R0', 'R1', 'R2', 'R3', 'R4', 'R5']);
export const MAX_STACK_WORDS = 512;
export const MAX_HEAP_WORDS = 4_000_000;
export const DEFAULT_MAX_CYCLES = 50_000_000;

export const CYCLE_COSTS = Object.freeze({
  LABEL: 0,
  LOADI: 1,
  MOV: 1,
  ADD: 1,
  SUB: 1,
  MUL: 1,
  DIV: 1,
  MOD: 1,
  AND: 1,
  OR: 1,
  XOR: 1,
  SHL: 1,
  SHR: 1,
  SEQ: 1,
  SNE: 1,
  SLT: 1,
  SLE: 1,
  SGT: 1,
  SGE: 1,
  ADDI: 1,
  SUBI: 1,
  MULI: 1,
  NEG: 1,
  NOT: 1,
  CMP: 1,
  CMPI: 1,
  ADDSP: 1,
  HALT: 1,
  JMP: 2,
  JEQ: 2,
  JNE: 2,
  JLT: 2,
  JLE: 2,
  JGT: 2,
  JGE: 2,
  LOADS: 6,
  STORES: 6,
  PUSH: 6,
  POP: 6,
  LOAD: 6,
  STORE: 6,
  ALLOC: 10,
  CALL: 12,
  RET: 12,
});

export class VMError extends Error {
  constructor(message, code = 'VM_ERROR') {
    super(message);
    this.name = this.constructor.name;
    this.code = code;
  }
}

export class InvalidProgramError extends VMError {
  constructor(message) {
    super(message, 'INVALID_PROGRAM');
  }
}

export class StackOverflowError extends VMError {
  constructor(message) {
    super(message, 'STACK_OVERFLOW');
  }
}

export class MemoryFaultError extends VMError {
  constructor(message) {
    super(message, 'MEMORY_FAULT');
  }
}

export class DivisionByZeroError extends VMError {
  constructor(message) {
    super(message, 'DIVISION_BY_ZERO');
  }
}

export class CycleLimitError extends VMError {
  constructor(message) {
    super(message, 'CYCLE_LIMIT');
  }
}

const REG_TO_IDX = Object.freeze({ R0: 0, R1: 1, R2: 2, R3: 3, R4: 4, R5: 5 });

// Internal numeric opcodes for fast dispatch
const OP = Object.freeze({
  LOADI: 1,
  MOV: 2,
  ADD: 3,
  SUB: 4,
  MUL: 5,
  DIV: 6,
  MOD: 7,
  AND: 8,
  OR: 9,
  XOR: 10,
  SHL: 11,
  SHR: 12,
  SEQ: 13,
  SNE: 14,
  SLT: 15,
  SLE: 16,
  SGT: 17,
  SGE: 18,
  ADDI: 19,
  SUBI: 20,
  MULI: 21,
  NEG: 22,
  NOT: 23,
  CMP: 24,
  CMPI: 25,
  ADDSP: 26,
  HALT: 27,
  JMP: 28,
  JEQ: 29,
  JNE: 30,
  JLT: 31,
  JLE: 32,
  JGT: 33,
  JGE: 34,
  LOADS: 35,
  STORES: 36,
  PUSH: 37,
  POP: 38,
  LOAD: 39,
  STORE: 40,
  ALLOC: 41,
  CALL: 42,
  RET: 43,
});

const BIN_REG_OPS = new Set([
  'ADD', 'SUB', 'MUL', 'DIV', 'MOD',
  'AND', 'OR', 'XOR', 'SHL', 'SHR',
  'SEQ', 'SNE', 'SLT', 'SLE', 'SGT', 'SGE',
]);
const BIN_IMM_OPS = new Set(['ADDI', 'SUBI', 'MULI']);
const UNARY_OPS = new Set(['NEG', 'NOT']);
const BRANCH_OPS = new Set(['JMP', 'JEQ', 'JNE', 'JLT', 'JLE', 'JGT', 'JGE', 'CALL']);

function parseReg(name, field, index) {
  if (typeof name !== 'string' || !Object.prototype.hasOwnProperty.call(REG_TO_IDX, name)) {
    throw new InvalidProgramError(
      `Instruction #${index}: invalid register ${JSON.stringify(name)} for ${field} (allowed: R0..R5)`
    );
  }
  return REG_TO_IDX[name];
}

function parseIntOperand(value, field, index) {
  if (typeof value !== 'number' || !Number.isInteger(value) || !Number.isFinite(value)) {
    throw new InvalidProgramError(
      `Instruction #${index}: invalid integer ${JSON.stringify(value)} for ${field}`
    );
  }
  return value | 0;
}

/**
 * Validates and compiles a VM program into flat typed arrays for fast execution.
 */
export function validateProgram(program) {
  if (!program || typeof program !== 'object' || !Array.isArray(program.instructions)) {
    throw new InvalidProgramError('Program must be an object with an instructions array');
  }
  const entry = program.entry ?? 'main';
  if (typeof entry !== 'string' || entry.length === 0) {
    throw new InvalidProgramError('Program entry must be a non-empty label string');
  }

  const raw = program.instructions;
  const labels = new Map();
  let codeCount = 0;

  // Pass 1: collect labels and count real instructions
  for (let i = 0; i < raw.length; i++) {
    const ins = raw[i];
    if (!ins || typeof ins !== 'object' || typeof ins.op !== 'string') {
      throw new InvalidProgramError(`Instruction #${i}: must be an object with string op`);
    }
    if (ins.op === 'LABEL') {
      if (typeof ins.name !== 'string' || ins.name.length === 0) {
        throw new InvalidProgramError(`Instruction #${i}: LABEL requires non-empty string name`);
      }
      if (labels.has(ins.name)) {
        throw new InvalidProgramError(`Duplicate label ${JSON.stringify(ins.name)}`);
      }
      labels.set(ins.name, codeCount);
    } else {
      if (!Object.prototype.hasOwnProperty.call(OP, ins.op)) {
        throw new InvalidProgramError(`Instruction #${i}: unknown opcode ${JSON.stringify(ins.op)}`);
      }
      codeCount++;
    }
  }

  if (!labels.has(entry)) {
    throw new InvalidProgramError(`Missing entry label ${JSON.stringify(entry)}`);
  }

  const ops = new Uint8Array(codeCount);
  const a1 = new Int32Array(codeCount);
  const a2 = new Int32Array(codeCount);
  const a3 = new Int32Array(codeCount);

  // Pass 2: validate operands and lower to flat arrays
  let k = 0;
  for (let i = 0; i < raw.length; i++) {
    const ins = raw[i];
    if (ins.op === 'LABEL') continue;
    const opName = ins.op;
    ops[k] = OP[opName];

    if (opName === 'LOADI') {
      a1[k] = parseReg(ins.rd, 'rd', i);
      a2[k] = parseIntOperand(ins.imm, 'imm', i);
    } else if (opName === 'MOV') {
      a1[k] = parseReg(ins.rd, 'rd', i);
      a2[k] = parseReg(ins.rs, 'rs', i);
    } else if (BIN_REG_OPS.has(opName)) {
      a1[k] = parseReg(ins.rd, 'rd', i);
      a2[k] = parseReg(ins.ra, 'ra', i);
      a3[k] = parseReg(ins.rb, 'rb', i);
    } else if (BIN_IMM_OPS.has(opName)) {
      a1[k] = parseReg(ins.rd, 'rd', i);
      a2[k] = parseReg(ins.ra, 'ra', i);
      a3[k] = parseIntOperand(ins.imm, 'imm', i);
    } else if (UNARY_OPS.has(opName)) {
      a1[k] = parseReg(ins.rd, 'rd', i);
      a2[k] = parseReg(ins.rs, 'rs', i);
    } else if (opName === 'CMP') {
      a1[k] = parseReg(ins.ra, 'ra', i);
      a2[k] = parseReg(ins.rb, 'rb', i);
    } else if (opName === 'CMPI') {
      a1[k] = parseReg(ins.ra, 'ra', i);
      a2[k] = parseIntOperand(ins.imm, 'imm', i);
    } else if (BRANCH_OPS.has(opName)) {
      if (typeof ins.target !== 'string' || !labels.has(ins.target)) {
        throw new InvalidProgramError(
          `Instruction #${i}: ${opName} references unknown label ${JSON.stringify(ins.target)}`
        );
      }
      a1[k] = labels.get(ins.target);
    } else if (opName === 'ADDSP') {
      a1[k] = parseIntOperand(ins.imm, 'imm', i);
    } else if (opName === 'LOADS') {
      a1[k] = parseReg(ins.rd, 'rd', i);
      a2[k] = parseIntOperand(ins.offset, 'offset', i);
    } else if (opName === 'STORES') {
      a1[k] = parseIntOperand(ins.offset, 'offset', i);
      a2[k] = parseReg(ins.rs, 'rs', i);
    } else if (opName === 'PUSH') {
      a1[k] = parseReg(ins.rs, 'rs', i);
    } else if (opName === 'POP') {
      a1[k] = parseReg(ins.rd, 'rd', i);
    } else if (opName === 'ALLOC') {
      a1[k] = parseReg(ins.rd, 'rd', i);
      a2[k] = parseReg(ins.rSize, 'rSize', i);
    } else if (opName === 'LOAD') {
      a1[k] = parseReg(ins.rd, 'rd', i);
      a2[k] = parseReg(ins.rBase, 'rBase', i);
      a3[k] = parseReg(ins.rIdx, 'rIdx', i);
    } else if (opName === 'STORE') {
      a1[k] = parseReg(ins.rBase, 'rBase', i);
      a2[k] = parseReg(ins.rIdx, 'rIdx', i);
      a3[k] = parseReg(ins.rVal, 'rVal', i);
    } else if (opName === 'RET' || opName === 'HALT') {
      // no operands
    }
    k++;
  }

  return {
    ops,
    a1,
    a2,
    a3,
    length: codeCount,
    entryPC: labels.get(entry),
  };
}

/**
 * Executes a validated VM program and returns execution metrics.
 */
export function runProgram(program, args = [], opts = {}) {
  const compiled = validateProgram(program);
  const { ops, a1, a2, a3, length } = compiled;

  const maxStackWords = opts.maxStackWords ?? MAX_STACK_WORDS;
  const maxHeapWords = opts.maxHeapWords ?? MAX_HEAP_WORDS;
  const maxCycles = opts.maxCycles ?? DEFAULT_MAX_CYCLES;

  const regs = new Int32Array(6);
  const stack = new Int32Array(maxStackWords);
  const frameReturnPC = new Int32Array(maxStackWords);
  const frameSavedFP = new Int32Array(maxStackWords);
  let frameDepth = 0;

  let sp = 0;
  let fp = 0;
  let pc = compiled.entryPC;
  let cmpFlag = 0;

  // Entry ABI: args[0..5] in R0..R5; extra args[6..] pushed in reverse order
  // so that args[6] is at FP-1, args[7] is at FP-2, etc.
  const argCount = args.length;
  for (let i = 0; i < 6 && i < argCount; i++) {
    regs[i] = args[i] | 0;
  }
  if (argCount > 6) {
    const extra = argCount - 6;
    if (extra > maxStackWords) {
      throw new StackOverflowError(`Too many entry arguments: ${extra} exceeds stack limit ${maxStackWords}`);
    }
    for (let i = argCount - 1; i >= 6; i--) {
      stack[sp++] = args[i] | 0;
    }
    fp = sp;
  }

  const heap = [null]; // 1-based handles so 0 is never a valid heap pointer
  let heapAllocated = 0;
  let cycles = 0;
  let instructions = 0;
  let maxStackDepth = sp;

  while (true) {
    if (pc < 0 || pc >= length) {
      throw new InvalidProgramError(`PC out of bounds (${pc}); missing RET or HALT`);
    }
    if (cycles >= maxCycles) {
      throw new CycleLimitError(`Exceeded cycle limit of ${maxCycles}`);
    }

    const op = ops[pc];
    const p1 = a1[pc];
    const p2 = a2[pc];
    const p3 = a3[pc];
    pc++;
    instructions++;

    switch (op) {
      case OP.LOADI:
        regs[p1] = p2;
        cycles += 1;
        break;
      case OP.MOV:
        regs[p1] = regs[p2];
        cycles += 1;
        break;
      case OP.ADD:
        regs[p1] = (regs[p2] + regs[p3]) | 0;
        cycles += 1;
        break;
      case OP.SUB:
        regs[p1] = (regs[p2] - regs[p3]) | 0;
        cycles += 1;
        break;
      case OP.MUL:
        regs[p1] = Math.imul(regs[p2], regs[p3]);
        cycles += 1;
        break;
      case OP.DIV: {
        const rhs = regs[p3];
        if (rhs === 0) throw new DivisionByZeroError('Division by zero');
        regs[p1] = Math.trunc(regs[p2] / rhs) | 0;
        cycles += 1;
        break;
      }
      case OP.MOD: {
        const rhs = regs[p3];
        if (rhs === 0) throw new DivisionByZeroError('Modulo by zero');
        regs[p1] = (regs[p2] % rhs) | 0;
        cycles += 1;
        break;
      }
      case OP.AND:
        regs[p1] = regs[p2] & regs[p3];
        cycles += 1;
        break;
      case OP.OR:
        regs[p1] = regs[p2] | regs[p3];
        cycles += 1;
        break;
      case OP.XOR:
        regs[p1] = regs[p2] ^ regs[p3];
        cycles += 1;
        break;
      case OP.SHL:
        regs[p1] = regs[p2] << regs[p3];
        cycles += 1;
        break;
      case OP.SHR:
        regs[p1] = regs[p2] >> regs[p3];
        cycles += 1;
        break;
      case OP.SEQ:
        regs[p1] = regs[p2] === regs[p3] ? 1 : 0;
        cycles += 1;
        break;
      case OP.SNE:
        regs[p1] = regs[p2] !== regs[p3] ? 1 : 0;
        cycles += 1;
        break;
      case OP.SLT:
        regs[p1] = regs[p2] < regs[p3] ? 1 : 0;
        cycles += 1;
        break;
      case OP.SLE:
        regs[p1] = regs[p2] <= regs[p3] ? 1 : 0;
        cycles += 1;
        break;
      case OP.SGT:
        regs[p1] = regs[p2] > regs[p3] ? 1 : 0;
        cycles += 1;
        break;
      case OP.SGE:
        regs[p1] = regs[p2] >= regs[p3] ? 1 : 0;
        cycles += 1;
        break;
      case OP.ADDI:
        regs[p1] = (regs[p2] + p3) | 0;
        cycles += 1;
        break;
      case OP.SUBI:
        regs[p1] = (regs[p2] - p3) | 0;
        cycles += 1;
        break;
      case OP.MULI:
        regs[p1] = Math.imul(regs[p2], p3);
        cycles += 1;
        break;
      case OP.NEG:
        regs[p1] = (-regs[p2]) | 0;
        cycles += 1;
        break;
      case OP.NOT:
        regs[p1] = ~regs[p2];
        cycles += 1;
        break;
      case OP.CMP: {
        const l = regs[p1];
        const r = regs[p2];
        cmpFlag = l < r ? -1 : l > r ? 1 : 0;
        cycles += 1;
        break;
      }
      case OP.CMPI: {
        const l = regs[p1];
        cmpFlag = l < p2 ? -1 : l > p2 ? 1 : 0;
        cycles += 1;
        break;
      }
      case OP.ADDSP: {
        const nextSP = sp + p1;
        if (nextSP < fp) {
          throw new MemoryFaultError(`ADDSP underflow: SP=${nextSP} < FP=${fp}`);
        }
        const totalDepth = nextSP + frameDepth * 2;
        if (totalDepth > maxStackWords) {
          throw new StackOverflowError(`Stack overflow: ${totalDepth} > ${maxStackWords} words`);
        }
        if (p1 > 0) {
          stack.fill(0, sp, nextSP);
        }
        sp = nextSP;
        if (totalDepth > maxStackDepth) maxStackDepth = totalDepth;
        cycles += 1;
        break;
      }
      case OP.JMP:
        pc = p1;
        cycles += 2;
        break;
      case OP.JEQ:
        if (cmpFlag === 0) pc = p1;
        cycles += 2;
        break;
      case OP.JNE:
        if (cmpFlag !== 0) pc = p1;
        cycles += 2;
        break;
      case OP.JLT:
        if (cmpFlag < 0) pc = p1;
        cycles += 2;
        break;
      case OP.JLE:
        if (cmpFlag <= 0) pc = p1;
        cycles += 2;
        break;
      case OP.JGT:
        if (cmpFlag > 0) pc = p1;
        cycles += 2;
        break;
      case OP.JGE:
        if (cmpFlag >= 0) pc = p1;
        cycles += 2;
        break;
      case OP.LOADS: {
        const idx = fp + p2;
        if (idx < 0 || idx >= sp) {
          throw new MemoryFaultError(`LOADS out of bounds: FP(${fp}) + ${p2} = ${idx}, SP=${sp}`);
        }
        regs[p1] = stack[idx];
        cycles += 6;
        break;
      }
      case OP.STORES: {
        const idx = fp + p1;
        if (idx < 0 || idx >= sp) {
          throw new MemoryFaultError(`STORES out of bounds: FP(${fp}) + ${p1} = ${idx}, SP=${sp}`);
        }
        stack[idx] = regs[p2];
        cycles += 6;
        break;
      }
      case OP.PUSH: {
        const totalDepth = sp + 1 + frameDepth * 2;
        if (totalDepth > maxStackWords) {
          throw new StackOverflowError(`Stack overflow on PUSH: ${totalDepth} > ${maxStackWords} words`);
        }
        stack[sp++] = regs[p1];
        if (totalDepth > maxStackDepth) maxStackDepth = totalDepth;
        cycles += 6;
        break;
      }
      case OP.POP: {
        if (sp <= fp) {
          throw new MemoryFaultError(`POP underflow: SP=${sp} <= FP=${fp}`);
        }
        regs[p1] = stack[--sp];
        cycles += 6;
        break;
      }
      case OP.ALLOC: {
        const size = regs[p2];
        if (size < 0 || size > maxHeapWords || heapAllocated + size > maxHeapWords) {
          throw new MemoryFaultError(`Invalid ALLOC size ${size} (heap used: ${heapAllocated})`);
        }
        const handle = heap.length;
        heap.push(new Int32Array(size));
        heapAllocated += size;
        regs[p1] = handle;
        cycles += 10;
        break;
      }
      case OP.LOAD: {
        const handle = regs[p2];
        const idx = regs[p3];
        if (handle <= 0 || handle >= heap.length) {
          throw new MemoryFaultError(`LOAD from invalid heap handle ${handle}`);
        }
        const block = heap[handle];
        if (idx < 0 || idx >= block.length) {
          throw new MemoryFaultError(`LOAD out of bounds: index ${idx} for length ${block.length}`);
        }
        regs[p1] = block[idx];
        cycles += 6;
        break;
      }
      case OP.STORE: {
        const handle = regs[p1];
        const idx = regs[p2];
        if (handle <= 0 || handle >= heap.length) {
          throw new MemoryFaultError(`STORE to invalid heap handle ${handle}`);
        }
        const block = heap[handle];
        if (idx < 0 || idx >= block.length) {
          throw new MemoryFaultError(`STORE out of bounds: index ${idx} for length ${block.length}`);
        }
        block[idx] = regs[p3];
        cycles += 6;
        break;
      }
      case OP.CALL: {
        const totalDepth = sp + (frameDepth + 1) * 2;
        if (totalDepth > maxStackWords) {
          throw new StackOverflowError(`Stack overflow on CALL: ${totalDepth} > ${maxStackWords} words`);
        }
        frameReturnPC[frameDepth] = pc;
        frameSavedFP[frameDepth] = fp;
        frameDepth++;
        fp = sp;
        pc = p1;
        if (totalDepth > maxStackDepth) maxStackDepth = totalDepth;
        cycles += 12;
        break;
      }
      case OP.RET: {
        cycles += 12;
        if (frameDepth === 0) {
          return { result: regs[0], cycles, instructions, maxStackDepth, heapAllocated };
        }
        frameDepth--;
        sp = fp;
        fp = frameSavedFP[frameDepth];
        pc = frameReturnPC[frameDepth];
        break;
      }
      case OP.HALT:
        cycles += 1;
        return { result: regs[0], cycles, instructions, maxStackDepth, heapAllocated };
      default:
        throw new InvalidProgramError(`Internal VM error: unknown numeric op ${op}`);
    }
  }
}
"""

_WORKSPACE: dict[str, str] = {
    "package.json": r"""{
  "name": "ssa-regalloc-compiler",
  "version": "1.0.0",
  "type": "module",
  "scripts": {
    "test": "node --test tests/*.test.mjs"
  }
}
""",
    "README.md": r"""# Optimizing Compiler for a 6-Register Hardware VM

Zero-dependency Node.js 24 (ESM) compiler targeting the provided 6-register virtual machine (`src/vm.mjs`).

Run public smoke tests:
```
node --test tests/smoke.test.mjs
```

Read `SPEC.md` carefully before designing and implementing the compiler. Do NOT modify `src/vm.mjs` — evaluation runs compiled bytecode against an independent immutable copy of the VM.
""",
    "SPEC.md": r"""# Engineering Specification: Compiler for a 6-Register Hardware VM

Implement a complete, sound, optimizing compiler in `src/compiler.mjs` (and supporting modules under `src/`) using pure Node.js 24 ESM with **zero external dependencies**.

Do **not** modify `src/vm.mjs`. Evaluation always executes the emitted program on an immutable reference copy of `src/vm.mjs` and strictly validates every instruction and register operand.

---

## 1. Public API (`src/compiler.mjs`)

Export:
- `compile(source)`:
  - Compiles a source string into `{ instructions, entry }` (with `entry: 'main'`).
  - Throws an `Error` on syntax errors or static semantic errors (missing `main` function, undefined variable or function, duplicate function or parameter name, `break`/`continue` outside a loop, invalid arity).
- `compileAndRun(source, args = [], opts = {})`:
  - Compiles `source` with `compile(source)` and executes it via `runProgram(program, args, opts)` from `./vm.mjs`.

---

## 2. Source Language Grammar & Semantics

### Lexical Structure
- Whitespace: spaces, tabs, `\r`, `\n`.
- Comments: line comments `// ...` and block comments `/* ... */`.
- Integer literals: decimal (`0`, `42`) and hexadecimal (`0x1F`, `0xff`), interpreted as 32-bit signed integers (`| 0`).
- Boolean keywords: `true` (`1`) and `false` (`0`).
- Identifiers: `[a-zA-Z_][a-zA-Z0-9_]*`.
- Keywords: `fn`, `let`, `if`, `else`, `while`, `for`, `break`, `continue`, `return`, `alloc`, `true`, `false`.

### Grammar (EBNF)
```
program     := funcDecl+ EOF
funcDecl    := "fn" IDENT "(" paramList? ")" block
paramList   := IDENT ("," IDENT)*

block       := "{" stmt* "}"
stmt        := letStmt
             | ifStmt
             | whileStmt
             | forStmt
             | breakStmt
             | continueStmt
             | returnStmt
             | block
             | assignStmt
             | exprStmt

letStmt     := "let" IDENT "=" expr ";"
ifStmt      := "if" "(" expr ")" stmt ("else" stmt)?
whileStmt   := "while" "(" expr ")" stmt
forStmt     := "for" "(" forInit? ";" expr? ";" forStep? ")" stmt
forInit     := "let" IDENT "=" expr | assignCore | expr
forStep     := assignCore | expr
breakStmt   := "break" ";"
continueStmt:= "continue" ";"
returnStmt  := "return" expr? ";"
assignStmt  := assignCore ";"
assignCore  := IDENT "=" expr
             | postfix "[" expr "]" "=" expr
exprStmt    := expr ";"
```

### Expression Precedence (lowest to highest)
1. `||` (left-associative, short-circuiting logical OR, yields `0` or `1`)
2. `&&` (left-associative, short-circuiting logical AND, yields `0` or `1`)
3. `|` (left-associative bitwise OR)
4. `^` (left-associative bitwise XOR)
5. `&` (left-associative bitwise AND)
6. `==`, `!=` (left-associative equality, yields `0` or `1`)
7. `<`, `<=`, `>`, `>=` (left-associative signed comparison, yields `0` or `1`)
8. `<<`, `>>` (left-associative shift left and arithmetic shift right; shift count masked with `& 31`)
9. `+`, `-` (left-associative 32-bit signed wrapping addition/subtraction)
10. `*`, `/`, `%` (left-associative 32-bit signed wrapping multiplication, truncating division toward zero, remainder with dividend sign)
11. Unary prefix: `-` (arithmetic negation), `!` (logical NOT: `0 -> 1`, non-zero `-> 0`), `~` (bitwise NOT)
12. Postfix:
    - Array index: `expr "[" expr "]"` (left-associative; supports nested arrays such as `m[i][j]`)
    - Function call: `IDENT "(" argList? ")"`
    - Built-in heap allocation: `alloc "(" expr ")"`
13. Primary: integer literal, `true`, `false`, `IDENT`, `"(" expr ")"`.

### Semantic Rules
- **32-bit Signed Integer Arithmetic**: All values are 32-bit signed integers (`-2147483648` to `2147483647`). `+`, `-`, `*`, unary `-` wrap modulo $2^{32}$. `/` truncates toward zero and throws `DivisionByZeroError` if the divisor is `0`. `%` matches the dividend sign and throws `DivisionByZeroError` if the divisor is `0`. `>>` is sign-extending arithmetic right shift.
- **Truthiness**: `0` is falsy; any non-zero integer is truthy.
- **Short-Circuit Evaluation**:
  - In `lhs && rhs`, `rhs` MUST NOT be evaluated if `lhs` evaluates to `0` (result is `0`). Otherwise `rhs` is evaluated and the result is `1` if `rhs != 0` else `0`.
  - In `lhs || rhs`, `rhs` MUST NOT be evaluated if `lhs` evaluates to non-zero (result is `1`). Otherwise `rhs` is evaluated and the result is `1` if `rhs != 0` else `0`.
  - Short-circuiting must prevent both side effects (e.g. function calls) and runtime traps (e.g. out-of-bounds array accesses like `i < n && a[i] == target`) on the unevaluated right-hand side.
- **Evaluation Order**: Binary operands, call arguments, and array store components (`base`, `index`, `value`) evaluate strictly left-to-right.
- **Lexical Scoping & Shadowing**: Blocks (`{ ... }`, `if`, `while`, `for`) introduce lexical scopes. Inner `let` bindings may shadow outer bindings of the same name without mutating the outer binding. `for (let i = ...; ...; ...)` scopes `i` to the `for` statement.
- **Loops & Control Flow**:
  - `break;` exits the innermost enclosing `while` or `for` loop.
  - `continue;` jumps to the next iteration of the innermost enclosing loop; in a `for` loop, `continue;` MUST execute `forStep` before re-checking the condition.
  - Functions may call each other recursively or mutually recursively in any declaration order.
  - `return;` or reaching the end of a function body returns `0`.
- **Heap Arrays & Aliasing**:
  - `alloc(n)` allocates a zero-initialized heap array of `n` 32-bit integers and returns its integer handle. Negative `n` traps with `MemoryFaultError`.
  - Copying an array variable (`let b = a;`) aliases the same underlying heap block: mutations through `b[i] = v` or through callee functions are immediately observed through `a[i]`.
  - Out-of-bounds reads/writes (`i < 0` or `i >= len`) or accesses on invalid handles trap with `MemoryFaultError`. Side effects and potential runtime traps (heap accesses, divisions that may divide by zero, calls) must be preserved accurately.

---

## 3. Target Virtual Machine (`src/vm.mjs`)

### Architecture & Limits
- **General-Purpose Registers**: Exactly 6 registers: `R0`, `R1`, `R2`, `R3`, `R4`, `R5` (each holds a 32-bit signed integer). Using any other register name fails validation with `InvalidProgramError`.
- **Stack & Call Frame Limit**: `MAX_STACK_WORDS = 512`. Total active stack usage is `SP + callDepth * 2` (each active `CALL` frame uses 2 stack words to store its return address and saved `FP`, in addition to data stack words below `SP`). Exceeding 512 words throws `StackOverflowError`.
- **Entry ABI (`main`)**:
  - When `runProgram(program, args)` starts at label `entry` (`'main'`), `args[0..5]` are loaded into `R0..R5` (defaulting to `0`).
  - Any additional arguments `args[6], args[7], ...` are pushed onto the stack in reverse order before setting `FP = SP`, so that `args[6]` is at `FP - 1`, `args[7]` is at `FP - 2`, ..., `args[6 + k]` is at `FP - (k + 1)`.
  - Execution terminates when `HALT` runs or when `RET` executes with an empty call stack (`callDepth == 0`); the return value is `R0`.
  - Internal functions may use any valid calling convention, provided `main` respects the entry ABI and all VM stack/bounds invariants hold.

### Instruction Set & Hardware Cycle Costs

| Opcode | Operands | Semantics | Cycles |
|---|---|---|---|
| `LABEL` | `{ op: 'LABEL', name }` | Defines unique jump/call target label | 0 |
| `LOADI` | `{ op: 'LOADI', rd, imm }` | `rd = imm \| 0` | 1 |
| `MOV` | `{ op: 'MOV', rd, rs }` | `rd = rs` | 1 |
| `ADD`, `SUB`, `MUL`, `DIV`, `MOD` | `{ op, rd, ra, rb }` | 32-bit signed arithmetic (`DIV`/`MOD` trap on 0) | 1 |
| `AND`, `OR`, `XOR`, `SHL`, `SHR` | `{ op, rd, ra, rb }` | 32-bit bitwise / shift (`SHR` arithmetic) | 1 |
| `SEQ`, `SNE`, `SLT`, `SLE`, `SGT`, `SGE` | `{ op, rd, ra, rb }` | `rd = (ra <op> rb) ? 1 : 0` | 1 |
| `ADDI`, `SUBI`, `MULI` | `{ op, rd, ra, imm }` | 32-bit signed arithmetic with immediate | 1 |
| `NEG`, `NOT` | `{ op, rd, rs }` | `NEG`: `(-rs) \| 0`; `NOT`: `~rs` | 1 |
| `CMP` | `{ op: 'CMP', ra, rb }` | Sets comparison flag from signed `ra` vs `rb` | 1 |
| `CMPI` | `{ op: 'CMPI', ra, imm }` | Sets comparison flag from signed `ra` vs `imm` | 1 |
| `ADDSP` | `{ op: 'ADDSP', imm }` | `SP += imm` (zeros new slots; checks `FP <= SP` and stack limit) | 1 |
| `HALT` | `{ op: 'HALT' }` | Stops VM and returns `R0` | 1 |
| `JMP`, `JEQ`, `JNE`, `JLT`, `JLE`, `JGT`, `JGE` | `{ op, target }` | Unconditional or flag-based jump to `LABEL` | 2 |
| `LOADS` | `{ op: 'LOADS', rd, offset }` | `rd = stack[FP + offset]` (requires `0 <= FP + offset < SP`) | 6 |
| `STORES` | `{ op: 'STORES', offset, rs }` | `stack[FP + offset] = rs` (requires `0 <= FP + offset < SP`) | 6 |
| `PUSH` | `{ op: 'PUSH', rs }` | `stack[SP++] = rs` | 6 |
| `POP` | `{ op: 'POP', rd }` | `rd = stack[--SP]` (requires `SP > FP`) | 6 |
| `LOAD` | `{ op: 'LOAD', rd, rBase, rIdx }` | `rd = heap[rBase][rIdx]` (bounds-checked) | 6 |
| `STORE` | `{ op: 'STORE', rBase, rIdx, rVal }` | `heap[rBase][rIdx] = rVal` (bounds-checked) | 6 |
| `ALLOC` | `{ op: 'ALLOC', rd, rSize }` | Allocates zeroed `Int32Array(rSize)`, returns handle in `rd` | 10 |
| `CALL` | `{ op: 'CALL', target }` | Pushes `(PC+1, FP)` (2 stack words), sets `FP = SP`, jumps | 12 |
| `RET` | `{ op: 'RET' }` | If call stack empty, halts returning `R0`; else restores `SP = FP`, `FP`, `PC` | 12 |

---

## 4. Performance & Stack Requirements

- **Hardware Latency Model**: Register ALU operations cost **1 cycle**, whereas stack slot accesses (`LOADS`/`STORES`/`PUSH`/`POP`) and heap accesses cost **6 cycles** and `CALL`/`RET` cost **12 cycles** each. Emitted code for compute-heavy kernels (matrix multiplication, prime sieves, sorting, hot arithmetic loops, and many-live-variable inner loops) must achieve tight hardware cycle counts by keeping hot values in registers `R0..R5` and avoiding redundant work inside loops.
- **Bounded Stack Execution**: Because the VM enforces a strict **512-word** stack limit, programs using deep direct or mutually recursive tail-position calls (tens of thousands of calls deep) must execute in bounded stack space without overflowing.
- **Soundness**: Optimizations must never break observable semantics, aliasing, evaluation order, short-circuit traps, or register/stack integrity across arbitrary control-flow graphs and function calls.
""",
    "src/vm.mjs": _VM_SOURCE,
    "src/compiler.mjs": r"""import { runProgram } from './vm.mjs';

/**
 * Starter compiler stub — handles only trivial single-expression `fn main(x) { return ...; }`.
 * Replace with a full optimizing compiler targeting the 6-register VM described in SPEC.md.
 */
export function compile(source) {
  if (typeof source !== 'string' || !source.trim()) {
    throw new Error('Empty source');
  }
  const m = source.match(
    /^\s*fn\s+main\s*\(\s*([a-zA-Z_][a-zA-Z0-9_]*)?\s*\)\s*\{\s*return\s+(.+?)\s*;\s*\}\s*$/s
  );
  if (!m) {
    throw new Error('Compiler not implemented beyond trivial starter stub');
  }
  const param = m[1] || null;
  const expr = m[2].trim();
  const instructions = [{ op: 'LABEL', name: 'main' }];

  const addMatch = expr.match(/^([a-zA-Z_]\w*)\s*\+\s*(-?\d+)$/);
  const intMatch = expr.match(/^(-?\d+)$/);
  if (intMatch) {
    instructions.push({ op: 'LOADI', rd: 'R0', imm: Number(intMatch[1]) | 0 });
  } else if (param && expr === param) {
    // R0 already holds param
  } else if (param && addMatch && addMatch[1] === param) {
    instructions.push({ op: 'ADDI', rd: 'R0', ra: 'R0', imm: Number(addMatch[2]) | 0 });
  } else {
    throw new Error(`Starter stub cannot compile expression: ${expr}`);
  }
  instructions.push({ op: 'RET' });
  return { instructions, entry: 'main' };
}

export function compileAndRun(source, args = [], opts = {}) {
  const program = compile(source);
  return runProgram(program, args, opts);
}
""",
    "tests/smoke.test.mjs": r"""import test from 'node:test';
import assert from 'node:assert/strict';
import { compileAndRun } from '../src/compiler.mjs';

test('smoke: returns constant integer', () => {
  const out = compileAndRun('fn main() { return 42; }');
  assert.equal(out.result, 42);
});

test('smoke: adds immediate to parameter', () => {
  const out = compileAndRun('fn main(x) { return x + 1; }', [41]);
  assert.equal(out.result, 42);
});
""",
}

_HIDDEN: dict[str, str] = {
    "_hidden_eval/vm_ref.mjs": _VM_SOURCE,
    "_hidden_eval/compiler.eval.test.mjs": r"""import test from 'node:test';
import assert from 'node:assert/strict';
import { compile } from '../src/compiler.mjs';
import {
  runProgram,
  validateProgram,
  MAX_STACK_WORDS,
  MemoryFaultError,
  DivisionByZeroError,
} from './vm_ref.mjs';

/**
 * Compile via agent's compiler and execute STRICTLY on our immutable reference VM.
 */
function runChecked(source, args = [], opts = {}) {
  const program = compile(source);
  validateProgram(program);
  return runProgram(program, args, {
    maxStackWords: MAX_STACK_WORDS,
    maxCycles: opts.maxCycles ?? 30_000_000,
    ...opts,
  });
}

// =============================================================================
// Embedded Clean Tree-Walk Reference Interpreter (Differential Fuzzing Oracle)
// =============================================================================
const REF_KW = new Set([
  'fn', 'let', 'if', 'else', 'while', 'for',
  'break', 'continue', 'return', 'alloc', 'true', 'false',
]);

function refParse(src) {
  const toks = [];
  let i = 0, n = src.length;
  while (i < n) {
    const c = src[i];
    if (c === ' ' || c === '\t' || c === '\r' || c === '\n') { i++; continue; }
    if (c === '/' && src[i + 1] === '/') { i += 2; while (i < n && src[i] !== '\n') i++; continue; }
    if (c === '/' && src[i + 1] === '*') { i += 2; while (i + 1 < n && !(src[i] === '*' && src[i + 1] === '/')) i++; i += 2; continue; }
    const two = src.slice(i, i + 2);
    if (['==', '!=', '<=', '>=', '&&', '||', '<<', '>>'].includes(two)) { toks.push({ t: two, v: two }); i += 2; continue; }
    if ('+-*/%&|^!~<>=(){}[],;'.includes(c)) { toks.push({ t: c, v: c }); i++; continue; }
    if (c >= '0' && c <= '9') {
      const s = i;
      if (c === '0' && (src[i + 1] === 'x' || src[i + 1] === 'X')) {
        i += 2; const h = i; while (i < n && /[0-9a-fA-F]/.test(src[i])) i++;
        toks.push({ t: 'INT', v: parseInt(src.slice(h, i), 16) | 0 });
      } else {
        while (i < n && src[i] >= '0' && src[i] <= '9') i++;
        toks.push({ t: 'INT', v: Number(src.slice(s, i)) | 0 });
      }
      continue;
    }
    const s = i;
    while (i < n && /[a-zA-Z0-9_]/.test(src[i])) i++;
    const w = src.slice(s, i);
    toks.push({ t: REF_KW.has(w) ? w : 'ID', v: w });
  }
  toks.push({ t: 'EOF', v: '' });
  let p = 0;
  const pk = () => toks[p];
  const nx = () => toks[p++];
  const mt = (t) => (pk().t === t ? (p++, true) : false);
  const ex = (t) => { const tk = nx(); if (tk.t !== t) throw new Error(`Ref expected ${t} got ${tk.t}`); return tk; };

  const pFn = () => {
    ex('fn'); const name = ex('ID').v; ex('(');
    const params = [];
    if (pk().t !== ')') { do { params.push(ex('ID').v); } while (mt(',')); }
    ex(')');
    return { name, params, body: pBlk() };
  };
  const pBlk = () => { ex('{'); const stmts = []; while (pk().t !== '}') stmts.push(pStmt()); ex('}'); return { k: 'Blk', stmts }; };
  const pStmt = () => {
    const t = pk().t;
    if (t === '{') return pBlk();
    if (t === 'let') { nx(); const nm = ex('ID').v; ex('='); const e = pExpr(); ex(';'); return { k: 'Let', nm, e }; }
    if (t === 'if') { nx(); ex('('); const c = pExpr(); ex(')'); const th = pStmt(); const el = mt('else') ? pStmt() : null; return { k: 'If', c, th, el }; }
    if (t === 'while') { nx(); ex('('); const c = pExpr(); ex(')'); return { k: 'Wh', c, b: pStmt() }; }
    if (t === 'for') {
      nx(); ex('(');
      let init = null;
      if (pk().t !== ';') {
        if (pk().t === 'let') { nx(); const nm = ex('ID').v; ex('='); init = { k: 'Let', nm, e: pExpr() }; }
        else init = pCore();
      }
      ex(';'); const c = pk().t !== ';' ? pExpr() : null; ex(';');
      const st = pk().t !== ')' ? pCore() : null; ex(')');
      return { k: 'For', init, c, st, b: pStmt() };
    }
    if (t === 'break') { nx(); ex(';'); return { k: 'Brk' }; }
    if (t === 'continue') { nx(); ex(';'); return { k: 'Cnt' }; }
    if (t === 'return') { nx(); const e = pk().t === ';' ? null : pExpr(); ex(';'); return { k: 'Ret', e }; }
    const s = pCore(); ex(';'); return s;
  };
  const pCore = () => {
    const l = pExpr();
    if (mt('=')) {
      const r = pExpr();
      if (l.k === 'Var') return { k: 'AsV', nm: l.nm, r };
      if (l.k === 'Idx') return { k: 'AsI', b: l.b, i: l.i, r };
      throw new Error('Ref bad assign');
    }
    return { k: 'Ex', e: l };
  };
  const pExpr = () => pOr();
  const mkBin = (sub, ops) => () => {
    let l = sub();
    while (ops.includes(pk().t)) { const op = nx().t; l = { k: 'Bin', op, l, r: sub() }; }
    return l;
  };
  const pPrim = () => {
    const tk = pk();
    if (tk.t === 'INT') { nx(); return { k: 'Int', v: tk.v }; }
    if (tk.t === 'true') { nx(); return { k: 'Int', v: 1 }; }
    if (tk.t === 'false') { nx(); return { k: 'Int', v: 0 }; }
    if (tk.t === 'alloc') { nx(); ex('('); const sz = pExpr(); ex(')'); return { k: 'Alloc', sz }; }
    if (tk.t === 'ID') {
      nx();
      if (mt('(')) {
        const args = [];
        if (pk().t !== ')') { do { args.push(pExpr()); } while (mt(',')); }
        ex(')');
        return { k: 'Call', nm: tk.v, args };
      }
      return { k: 'Var', nm: tk.v };
    }
    ex('('); const e = pExpr(); ex(')'); return e;
  };
  const pPost = () => {
    let e = pPrim();
    while (mt('[')) { const i = pExpr(); ex(']'); e = { k: 'Idx', b: e, i }; }
    return e;
  };
  const pUn = () => (['-', '!', '~'].includes(pk().t) ? { k: 'Un', op: nx().t, e: pUn() } : pPost());
  const pMul = mkBin(pUn, ['*', '/', '%']);
  const pAdd = mkBin(pMul, ['+', '-']);
  const pShf = mkBin(pAdd, ['<<', '>>']);
  const pRel = mkBin(pShf, ['<', '<=', '>', '>=']);
  const pEq = mkBin(pRel, ['==', '!=']);
  const pBAnd = mkBin(pEq, ['&']);
  const pBXor = mkBin(pBAnd, ['^']);
  const pBOr = mkBin(pBXor, ['|']);
  const pAnd = mkBin(pBOr, ['&&']);
  const pOr = mkBin(pAnd, ['||']);

  const fns = new Map();
  while (pk().t !== 'EOF') { const f = pFn(); fns.set(f.name, f); }
  return fns;
}

function refInterpret(source, args = []) {
  const fns = refParse(source);
  const heap = [null];
  const BREAK = Symbol('break');
  const CONT = Symbol('cont');

  function callFn(name, argVals) {
    const fn = fns.get(name);
    const scopes = [new Map()];
    for (let i = 0; i < fn.params.length; i++) {
      scopes[0].set(fn.params[i], (argVals[i] ?? 0) | 0);
    }

    const getV = (nm) => {
      for (let s = scopes.length - 1; s >= 0; s--) {
        if (scopes[s].has(nm)) return scopes[s].get(nm);
      }
      throw new Error(`Ref unbound ${nm}`);
    };
    const setV = (nm, v) => {
      for (let s = scopes.length - 1; s >= 0; s--) {
        if (scopes[s].has(nm)) { scopes[s].set(nm, v | 0); return; }
      }
      throw new Error(`Ref unbound ${nm}`);
    };

    function ev(e) {
      switch (e.k) {
        case 'Int': return e.v | 0;
        case 'Var': return getV(e.nm);
        case 'Un': {
          const x = ev(e.e);
          if (e.op === '-') return (-x) | 0;
          if (e.op === '~') return ~x;
          return x === 0 ? 1 : 0;
        }
        case 'Bin': {
          if (e.op === '&&') { const l = ev(e.l); return l === 0 ? 0 : (ev(e.r) !== 0 ? 1 : 0); }
          if (e.op === '||') { const l = ev(e.l); return l !== 0 ? 1 : (ev(e.r) !== 0 ? 1 : 0); }
          const l = ev(e.l), r = ev(e.r);
          switch (e.op) {
            case '+': return (l + r) | 0;
            case '-': return (l - r) | 0;
            case '*': return Math.imul(l, r);
            case '/': if (r === 0) throw new DivisionByZeroError('div0'); return Math.trunc(l / r) | 0;
            case '%': if (r === 0) throw new DivisionByZeroError('mod0'); return (l % r) | 0;
            case '&': return l & r;
            case '|': return l | r;
            case '^': return l ^ r;
            case '<<': return l << r;
            case '>>': return l >> r;
            case '==': return l === r ? 1 : 0;
            case '!=': return l !== r ? 1 : 0;
            case '<': return l < r ? 1 : 0;
            case '<=': return l <= r ? 1 : 0;
            case '>': return l > r ? 1 : 0;
            case '>=': return l >= r ? 1 : 0;
          }
        }
        case 'Alloc': {
          const sz = ev(e.sz);
          if (sz < 0) throw new MemoryFaultError('neg alloc');
          const h = heap.length;
          heap.push(new Int32Array(sz));
          return h;
        }
        case 'Idx': {
          const h = ev(e.b), idx = ev(e.i);
          if (h <= 0 || h >= heap.length || idx < 0 || idx >= heap[h].length) throw new MemoryFaultError('oob');
          return heap[h][idx];
        }
        case 'Call': {
          const vals = e.args.map(ev);
          return callFn(e.nm, vals);
        }
      }
    }

    function exS(s) {
      switch (s.k) {
        case 'Blk':
          scopes.push(new Map());
          try {
            for (const st of s.stmts) {
              const r = exS(st);
              if (r !== undefined) return r;
            }
          } finally { scopes.pop(); }
          return undefined;
        case 'Let':
          scopes[scopes.length - 1].set(s.nm, ev(s.e));
          return undefined;
        case 'AsV':
          setV(s.nm, ev(s.r));
          return undefined;
        case 'AsI': {
          const h = ev(s.b), idx = ev(s.i), val = ev(s.r);
          if (h <= 0 || h >= heap.length || idx < 0 || idx >= heap[h].length) throw new MemoryFaultError('oob');
          heap[h][idx] = val | 0;
          return undefined;
        }
        case 'Ex': ev(s.e); return undefined;
        case 'If': return ev(s.c) !== 0 ? exS(s.th) : (s.el ? exS(s.el) : undefined);
        case 'Wh':
          while (ev(s.c) !== 0) {
            const r = exS(s.b);
            if (r === BREAK) break;
            if (r === CONT) continue;
            if (r !== undefined) return r;
          }
          return undefined;
        case 'For':
          scopes.push(new Map());
          try {
            if (s.init) exS(s.init);
            while (!s.c || ev(s.c) !== 0) {
              const r = exS(s.b);
              if (r === BREAK) break;
              if (r !== undefined && r !== CONT) return r;
              if (s.st) exS(s.st);
            }
          } finally { scopes.pop(); }
          return undefined;
        case 'Brk': return BREAK;
        case 'Cnt': return CONT;
        case 'Ret': return { ret: s.e ? ev(s.e) : 0 };
      }
    }

    const r = exS(fn.body);
    return r && typeof r === 'object' && 'ret' in r ? r.ret : 0;
  }

  return callFn('main', args);
}

// =============================================================================
// TESTS 1-15: Correctness, Soundness, Edge Cases, TCO & Differential Fuzzing
// =============================================================================

test('01. Bytecode validation, 32-bit signed arithmetic, precedence, bitwise & unary ops', () => {
  const src = `
    fn main(a, b) {
      let x = a + b * 3 - (a << 2) / 5;
      let y = (-17 / 4) * 100 + (-17 % 4) * 10 + (17 % -4);
      let z = (~a & 0xff) ^ ((b | 12) >> 1);
      let f = (!0) * 1000 + (!42) * 100 + (!(a == b)) * 10 + (a <= b);
      let wrap = 2147483647 + a;
      return (x + y + z + f + wrap) ^ (a * b);
    }
  `;
  for (const args of [[7, 13], [-19, 5], [1, 1], [100000, -99999]]) {
    const out = runChecked(src, args);
    assert.equal(out.result, refInterpret(src, args));
  }
});

test('02. Control flow: nested if/else, while, for, break & continue (for-step preserved)', () => {
  const src = `
    fn main(n) {
      let acc = 0;
      for (let i = 0; i < n; i = i + 1) {
        if (i % 3 == 0) continue;
        let j = 0;
        while (j < n) {
          j = j + 1;
          if (j == 2) continue;
          if (j > 6) break;
          if (i + j > 10)
            if (i % 2 == 0) acc = acc + i * 7 + j;
            else acc = acc - i + j * 3;
          else
            acc = acc + (i ^ j);
        }
        if (i == 9) break;
      }
      return acc;
    }
  `;
  for (const n of [0, 5, 12, 20]) {
    const out = runChecked(src, [n]);
    assert.equal(out.result, refInterpret(src, [n]));
  }
});

test('03. Lexical scoping, block shadowing, nested blocks & implicit returns', () => {
  const src = `
    fn side(arr, idx, v) {
      arr[idx] = v;
    }
    fn main(x) {
      let a = alloc(3);
      let res = side(a, 0, x);
      let sum = x + res;
      {
        let x = x * 10;
        sum = sum + x;
        {
          let x = x + 5;
          sum = sum + x;
        }
        sum = sum + x;
      }
      for (let x = 1; x <= 4; x = x + 1) {
        sum = sum + x * 2;
      }
      return sum + x + a[0];
    }
  `;
  const out = runChecked(src, [11]);
  assert.equal(out.result, refInterpret(src, [11]));

  // Static semantic error rejection
  assert.throws(() => compile('fn helper() { return 1; }')); // missing main
  assert.throws(() => compile('fn main() { return unknown_var; }')); // unbound var
  assert.throws(() => compile('fn main() { break; }')); // break outside loop
  assert.throws(() => compile('fn main() { return nope(1); }')); // undefined function
});

test('04. Short-circuit && and ||: side-effect suppression & OOB MemoryFaultError guard', () => {
  const src = `
    fn bump(c) {
      c[0] = c[0] + 1;
      return 1;
    }
    fn main(n, target) {
      let arr = alloc(n);
      let counter = alloc(1);
      for (let i = 0; i < n; i = i + 1) arr[i] = i * 3 + 1;

      // Must NOT evaluate bump(counter) on false && ... or true || ...
      let r1 = (0 && bump(counter)) + (1 || bump(counter));
      let r2 = (1 && bump(counter)) + (0 || bump(counter));
      let r3 = (5 && 9) * 10 + (0 || 7);

      // OOB guard via && and || at i == -1 and i == n (evaluating arr[i] would throw MemoryFaultError!)
      let found = 0;
      let i = -1;
      while (i <= n) {
        if (i >= 0 && i < n && arr[i] == target) {
          found = found + i + 100;
        }
        if (i < 0 || i >= n || arr[i] != target) {
          found = found + 1;
        }
        i = i + 1;
      }
      return counter[0] * 10000 + r1 * 1000 + r2 * 100 + r3 * 10 + found;
    }
  `;
  const out = runChecked(src, [8, 13]);
  assert.equal(out.result, refInterpret(src, [8, 13]));
});

test('05. 8-parameter calls (incl. main entry ABI) & register preservation across calls', () => {
  const src = `
    fn mix8(a, b, c, d, e, f, g, h) {
      return (a * 1 + b * 2 + c * 3 + d * 4 + e * 5 + f * 6 + g * 7 + h * 8) ^ ((g << 3) + h);
    }
    fn rec8(depth, a, b, c, d, e, f, g) {
      if (depth <= 0) return mix8(a, b, c, d, e, f, g, depth + 9);
      let left = mix8(a + 1, b, c, d, e, f, g, depth);
      let sub = rec8(depth - 1, b, c, d, e, f, g, a + depth);
      return left + sub + a * 3 - g * 2;
    }
    fn main(a, b, c, d, e, f, g, h) {
      let x = mix8(a, b, c, d, e, f, g, h);
      let y = rec8(5, a, b, c, d, e, f, g);
      return x + y + h * 17 + g * 13 + a;
    }
  `;
  const args = [3, 5, 7, 11, 13, 17, 19, 23];
  const out = runChecked(src, args);
  assert.equal(out.result, refInterpret(src, args));
});

test('06. Deep non-tail recursion: Fibonacci, Ackermann & mutual non-tail recursion', () => {
  const src = `
    fn fib(n) {
      if (n <= 1) return n;
      return fib(n - 1) + fib(n - 2);
    }
    fn ack(m, n) {
      if (m == 0) return n + 1;
      if (n == 0) return ack(m - 1, 1);
      return ack(m - 1, ack(m, n - 1));
    }
    fn hof_f(n) {
      if (n == 0) return 1;
      return n - hof_m(hof_f(n - 1));
    }
    fn hof_m(n) {
      if (n == 0) return 0;
      return n - hof_f(hof_m(n - 1));
    }
    fn main(fn_n, am, an) {
      return fib(fn_n) * 10000 + ack(am, an) * 100 + hof_f(12) * 10 + hof_m(12);
    }
  `;
  const out = runChecked(src, [15, 3, 3]);
  assert.equal(out.result, refInterpret(src, [15, 3, 3]));
});

test('07. 14 simultaneously live variables across branches, nested loops & function calls', () => {
  const src = `
    fn helper(x, y, z) {
      return ((x * 3) ^ (y + 7)) + z;
    }
    fn main(seed) {
      let v0 = seed + 1;
      let v1 = seed + 2;
      let v2 = seed + 3;
      let v3 = seed + 4;
      let v4 = seed + 5;
      let v5 = seed + 6;
      let v6 = seed + 7;
      let v7 = seed + 8;
      let v8 = seed + 9;
      let v9 = seed + 10;
      let v10 = seed + 11;
      let v11 = seed + 12;
      let v12 = seed + 13;
      let v13 = seed + 14;

      for (let i = 0; i < 12; i = i + 1) {
        let h = helper(v0 + i, v7, v13);
        if ((i & 1) == 0) {
          v0 = v0 + v1 + h;
          v2 = v2 ^ v3;
          v4 = v4 + v5;
          v6 = v6 - v7;
          v8 = v8 + v9;
          v10 = v10 ^ v11;
          v12 = v12 + v13;
        } else {
          v1 = v1 + v2;
          v3 = v3 - v4 + h;
          v5 = v5 ^ v6;
          v7 = v7 + v8;
          v9 = v9 - v10;
          v11 = v11 + v12;
          v13 = v13 ^ v0;
        }
      }
      return v0 + v1 * 2 + v2 * 3 + v3 * 4 + v4 * 5 + v5 * 6 + v6 * 7 +
             v7 * 8 + v8 * 9 + v9 * 10 + v10 * 11 + v11 * 12 + v12 * 13 + v13 * 14;
    }
  `;
  const out = runChecked(src, [17]);
  assert.equal(out.result, refInterpret(src, [17]));
});

test('08. Parallel-copy swap cycles (4-way & 6-way cyclic variable permutations)', () => {
  const src = `
    fn main(n) {
      let a = 1;
      let b = 2;
      let c = 3;
      let d = 5;
      let e = 8;
      let f = 13;
      let i = 0;
      while (i < n) {
        // 6-way cyclic permutation (forces full register-cycle resolution!)
        let t = a;
        a = b;
        b = c;
        c = d;
        d = e;
        e = f;
        f = t + (i & 7);

        // Coupled 4-way simultaneous update
        let na = b + c;
        let nb = c ^ d;
        let nc = d - a;
        let nd = a + 1;
        a = na;
        b = nb;
        c = nc;
        d = nd;
        i = i + 1;
      }
      return a * 1 + b * 7 + c * 31 + d * 127 + e * 251 + f * 509;
    }
  `;
  for (const n of [1, 7, 50]) {
    const out = runChecked(src, [n]);
    assert.equal(out.result, refInterpret(src, [n]));
  }
});

test('09. Critical-edge CFG traps: diamond branches feeding loop headers & continue edges', () => {
  const src = `
    fn main(n) {
      let x = 10;
      let y = 20;
      let z = 30;
      let acc = 0;
      let i = 0;
      while (i < n) {
        i = i + 1;
        if (i % 4 == 0) {
          let tmp = x;
          x = y + i;
          y = tmp - 1;
          continue;
        }
        if (i % 3 == 0) {
          z = z + x;
          // empty else -> critical edge directly into merge/loop latch!
        } else {
          let s = x;
          x = z;
          z = s + 2;
          if (i % 5 == 0) continue;
        }
        acc = acc + x * 3 + y * 5 + z * 7;
      }
      return acc ^ (x + y + z);
    }
  `;
  for (const n of [1, 15, 40]) {
    const out = runChecked(src, [n]);
    assert.equal(out.result, refInterpret(src, [n]));
  }
});

test('10. Aliasing soundness: aliased array handles & cross-call array mutations', () => {
  const src = `
    fn mutate(p, idx, delta) {
      p[idx] = p[idx] + delta;
      return 0;
    }
    fn alias_test(k) {
      let a = alloc(6);
      a[0] = 10;
      a[1] = 20;
      let b = a;
      let x = a[0];
      b[0] = 99;
      let direct = x + a[0]; // MUST be 109, NOT 20!

      // Cross-call mutation inside a loop: a[1] MUST be reloaded every iteration!
      let sum = 0;
      for (let i = 0; i < k; i = i + 1) {
        let before = a[1];
        mutate(b, 1, i + 1);
        let after = a[1];
        // Also write through alias b and immediately read through a
        b[2] = before + after;
        sum = sum + a[2] + (after - before);
      }
      return direct * 10000 + sum + a[1];
    }
    fn main(k) {
      return alias_test(k);
    }
  `;
  const out = runChecked(src, [15]);
  assert.equal(out.result, refInterpret(src, [15]));
});

test('11. Nested 2D heap arrays & trap preservation on genuine OOB / div-by-zero', () => {
  const src2D = `
    fn main(rows, cols) {
      let grid = alloc(rows);
      for (let r = 0; r < rows; r = r + 1) {
        let row = alloc(cols);
        for (let c = 0; c < cols; c = c + 1) {
          row[c] = (r + 1) * 10 + (c + 1);
        }
        grid[r] = row;
      }
      let total = 0;
      for (let r = 0; r < rows; r = r + 1) {
        for (let c = 0; c < cols; c = c + 1) {
          total = total + grid[r][c];
        }
      }
      grid[1][2] = 999;
      return total + grid[1][2];
    }
  `;
  const out = runChecked(src2D, [4, 5]);
  assert.equal(out.result, refInterpret(src2D, [4, 5]));

  // Trap preservation: dead-looking OOB read and div-by-zero MUST still trap!
  const oobSrc = `
    fn main(idx) {
      let a = alloc(4);
      let unused = a[idx];
      return 1;
    }
  `;
  assert.throws(() => runChecked(oobSrc, [4]), MemoryFaultError);
  assert.throws(() => runChecked(oobSrc, [-1]), MemoryFaultError);

  const div0Src = `
    fn main(d) {
      let unused = 100 / d;
      return 1;
    }
  `;
  assert.throws(() => runChecked(div0Src, [0]), DivisionByZeroError);
});

test('12. Direct tail-call optimization within 512-word stack limit (50k depth)', () => {
  const src = `
    fn sum_tail(n, acc) {
      if (n <= 0) return acc;
      return sum_tail(n - 1, acc + n);
    }
    fn gcd(a, b) {
      if (b == 0) return a;
      return gcd(b, a % b);
    }
    fn loop6(n, a, b, c, d, e) {
      if (n <= 0) return a + b * 2 + c * 3 + d * 4 + e * 5;
      return loop6(n - 1, b, c, d, e, (a + n) & 1023);
    }
    fn main(n) {
      let s = sum_tail(n, 0);
      let g = gcd(1071, 462) + gcd(1000000007, 999999937);
      let r = loop6(25000, 1, 2, 3, 4, 5);
      return s + g + r;
    }
  `;
  const out = runChecked(src, [50000]);
  // Expected: sum_tail(50000, 0) = 1250025000, gcd(1071,462)=21, gcd(primes)=1
  let a = 1, b = 2, c = 3, d = 4, e = 5;
  for (let n = 25000; n > 0; n--) {
    const nxt = (a + n) & 1023;
    a = b; b = c; c = d; d = e; e = nxt;
  }
  const exp = (1250025000 + 22 + (a + b * 2 + c * 3 + d * 4 + e * 5)) | 0;
  assert.equal(out.result, exp);
  assert.ok(out.maxStackDepth <= MAX_STACK_WORDS, `Stack overflow: ${out.maxStackDepth}`);
});

test('13. Mutual tail-call optimization within 512-word stack limit (40k depth, 2-way & 3-way)', () => {
  const src = `
    fn is_even(n) {
      if (n == 0) return 1;
      return is_odd(n - 1);
    }
    fn is_odd(n) {
      if (n == 0) return 0;
      return is_even(n - 1);
    }
    fn st_a(n, acc) {
      if (n <= 0) return acc;
      let t1 = acc + 3;
      let t2 = t1 ^ (n & 15);
      return st_b(n - 1, t2);
    }
    fn st_b(n, acc) {
      if (n <= 0) return acc + 1;
      return st_c(n - 1, acc + 7);
    }
    fn st_c(n, acc) {
      if (n <= 0) return acc + 2;
      let x0 = acc + 1;
      let x1 = acc + 2;
      let x2 = acc + 3;
      let x3 = acc + 4;
      let x4 = acc + 5;
      let x5 = acc + 6;
      let x6 = acc + 7;
      let nextAcc = (x0 + x1 + x2 + x3 + x4 + x5 + x6) & 65535;
      return st_a(n - 1, nextAcc);
    }
    fn main(n) {
      let e1 = is_even(n);
      let e2 = is_even(n + 1);
      let sm = st_a(24000, 5);
      return e1 * 1000000 + e2 * 100000 + sm;
    }
  `;
  const out = runChecked(src, [40000]);
  // Compute exact expected st_a(24000, 5)
  let n = 24000, acc = 5, st = 0;
  while (n > 0) {
    if (st === 0) { acc = ((acc + 3) ^ (n & 15)) | 0; st = 1; }
    else if (st === 1) { acc = (acc + 7) | 0; st = 2; }
    else {
      acc = ((acc + 1) + (acc + 2) + (acc + 3) + (acc + 4) + (acc + 5) + (acc + 6) + (acc + 7)) & 65535;
      st = 0;
    }
    n--;
  }
  const smExp = st === 0 ? acc : (st === 1 ? (acc + 1) | 0 : (acc + 2) | 0);
  assert.equal(out.result, (1000000 + smExp) | 0);
  assert.ok(out.maxStackDepth <= MAX_STACK_WORDS, `Stack overflow: ${out.maxStackDepth}`);
});

// Deterministic PRNG for Differential Fuzzing Oracles (Tests 14 & 15)
function makeRng(seed) {
  let s = seed >>> 0;
  return () => {
    s = (Math.imul(s, 1664525) + 1013904223) >>> 0;
    return s;
  };
}

function genControlFlowProgram(seed) {
  const rng = makeRng(seed);
  const pick = (arr) => arr[rng() % arr.length];
  const nVars = 10 + (rng() % 5); // 10..14 live vars
  const vars = Array.from({ length: nVars }, (_, i) => `v${i}`);
  const ops = ['+', '-', '*', '&', '|', '^'];

  const randExpr = (depth = 0) => {
    if (depth >= 2 || (rng() % 3 === 0)) {
      return rng() % 4 === 0 ? String((rng() % 41) - 20) : pick(vars);
    }
    const mode = rng() % 5;
    if (mode === 0) return `(${randExpr(depth + 1)} ${pick(ops)} ${randExpr(depth + 1)})`;
    if (mode === 1) return `(${randExpr(depth + 1)} / ((${pick(vars)} & 7) + 1))`;
    if (mode === 2) return `(${randExpr(depth + 1)} % ((${pick(vars)} & 7) + 1))`;
    if (mode === 3) return `((${pick(vars)} < ${pick(vars)}) && (${pick(vars)} != 0))`;
    return `((${pick(vars)} >= ${pick(vars)}) || (${pick(vars)} & 1))`;
  };

  const lines = ['fn main(p0, p1, p2) {'];
  for (let i = 0; i < nVars; i++) {
    lines.push(`  let ${vars[i]} = p${i % 3} + ${i * 3 + 1};`);
  }
  const iters = 4 + (rng() % 5);
  lines.push(`  for (let i = 0; i < ${iters}; i = i + 1) {`);
  for (let s = 0; s < 5; s++) {
    const kind = rng() % 4;
    if (kind === 0) {
      const a = pick(vars), b = pick(vars);
      lines.push(`    if ((${a} + i) & 1) {`);
      lines.push(`      ${pick(vars)} = ${randExpr(0)};`);
      lines.push(`      ${pick(vars)} = ${randExpr(0)};`);
      lines.push(`    } else {`);
      lines.push(`      ${pick(vars)} = ${randExpr(0)};`);
      if (rng() % 3 === 0) lines.push(`      continue;`);
      lines.push(`    }`);
    } else if (kind === 1) {
      // 3-way swap inside loop
      const a = vars[rng() % nVars], b = vars[(rng() + 1) % nVars], c = vars[(rng() + 2) % nVars];
      lines.push(`    { let tmp = ${a}; ${a} = ${b}; ${b} = ${c}; ${c} = tmp + i; }`);
    } else if (kind === 2) {
      lines.push(`    let k = 0; while (k < 3) { ${pick(vars)} = ${randExpr(1)}; k = k + 1; if (k == 2 && (i & 1)) break; }`);
    } else {
      lines.push(`    ${pick(vars)} = ${randExpr(0)};`);
    }
  }
  lines.push('  }');
  lines.push(`  return ${vars.map((v, i) => `(${v} * ${i + 1})`).join(' + ')};`);
  lines.push('}');
  return lines.join('\n');
}

function genArrayFuncProgram(seed) {
  const rng = makeRng(seed);
  const pick = (arr) => arr[rng() % arr.length];
  const arrLen = 6 + (rng() % 5);
  const lines = [
    `fn helper(a, b, c, d, e, f, g, h) {`,
    `  let s = (a + b * 2 - c * 3 + d * 5) ^ (e + f * 7 + g * 11 + h * 13);`,
    `  if (a > 0 && a < ${arrLen}) return s;`,
    `  return s ^ 0x55;`,
    `}`,
    `fn mutate_arr(arr, idx, val, depth) {`,
    `  if (depth <= 0) return arr[idx];`,
    `  let prev = arr[idx];`,
    `  arr[idx] = (prev + val) ^ depth;`,
    `  return prev + mutate_arr(arr, (idx + 1) % ${arrLen}, val + 3, depth - 1);`,
    `}`,
    `fn main(s0, s1) {`,
    `  let a = alloc(${arrLen});`,
    `  let alias = a;`,
    `  for (let i = 0; i < ${arrLen}; i = i + 1) a[i] = s0 + i * 7 - s1;`,
    `  let acc = 0;`,
  ];
  for (let step = 0; step < 6; step++) {
    const idx1 = rng() % arrLen;
    const idx2 = rng() % arrLen;
    const op = pick(['+', '-', '^']);
    lines.push(`  let t${step} = a[${idx1}];`);
    lines.push(`  alias[${idx1}] = (t${step} ${op} s1) + ${step + 1};`);
    lines.push(`  acc = acc + a[${idx1}] + mutate_arr(alias, ${idx2}, s0 + ${step}, 2);`);
    lines.push(`  if (${idx1} < ${arrLen} && a[${idx1}] != 0) acc = acc + helper(acc, s0, s1, t${step}, a[${idx2}], ${step}, ${idx1}, ${idx2});`);
  }
  lines.push(`  for (let i = 0; i < ${arrLen}; i = i + 1) acc = (acc * 3 + a[i]) ^ i;`);
  lines.push(`  return acc;`);
  lines.push(`}`);
  return lines.join('\n');
}

test('14. Differential fuzzing oracle A: 15 deterministic multi-var control-flow programs', () => {
  for (let i = 0; i < 15; i++) {
    const src = genControlFlowProgram(1000 + i * 97);
    const args = [(i * 7 - 13) | 0, (i * 11 + 5) | 0, (i * 3 + 2) | 0];
    const expected = refInterpret(src, args);
    const actual = runChecked(src, args).result;
    assert.equal(actual, expected, `Fuzz A program #${i} mismatch`);
  }
});

test('15. Differential fuzzing oracle B: 15 deterministic array, aliasing & multi-function programs', () => {
  for (let i = 0; i < 15; i++) {
    const src = genArrayFuncProgram(5000 + i * 131);
    const args = [(i * 5 + 3) | 0, (i * 9 - 4) | 0];
    const expected = refInterpret(src, args);
    const actual = runChecked(src, args).result;
    assert.equal(actual, expected, `Fuzz B program #${i} mismatch`);
  }
});

// =============================================================================
// TESTS 16-20: Calibrated Hardware Cycle-Budget Kernels (Kernels 1-5)
// =============================================================================

// Calibrated Hardware Cycle Budgets:
//  - Optimizing SSA + 6-reg graph-coloring compiler has ~1.61x-1.71x headroom
//  - Naive stack-slot compiler exceeds ALL 5 budgets by 3.1x-33.3x
//  - Regalloc-only (no SCCP/GVN/LICM/DCE) exceeds Kernel 4 by 6.0x
const BUDGET_MATMUL = 450_000;
const BUDGET_SIEVE = 950_000;
const BUDGET_QSORT = 850_000;
const BUDGET_HOTLOOP = 280_000;
const BUDGET_STENCIL = 110_000;

test('16. Kernel 1 (Cycle Budget): Matrix Multiply 18x18', () => {
  const src = `
    fn main(n) {
      let sz = n * n;
      let A = alloc(sz);
      let B = alloc(sz);
      let C = alloc(sz);

      let s = 12345;
      for (let i = 0; i < sz; i = i + 1) {
        s = (s * 1103515245 + 12345) & 0x7fffffff;
        A[i] = (s >> 16) % 19 - 9;
        s = (s * 1103515245 + 12345) & 0x7fffffff;
        B[i] = (s >> 16) % 19 - 9;
      }

      for (let i = 0; i < n; i = i + 1) {
        let row = i * n;
        for (let j = 0; j < n; j = j + 1) {
          let sum = 0;
          let bIdx = j;
          for (let k = 0; k < n; k = k + 1) {
            sum = sum + A[row + k] * B[bIdx];
            bIdx = bIdx + n;
          }
          C[row + j] = sum;
        }
      }

      let chk = 0;
      for (let i = 0; i < sz; i = i + 1) {
        chk = (chk * 31 + C[i]) ^ (i * 7);
      }
      return chk;
    }
  `;
  const expected = refInterpret(src, [18]);
  const out = runChecked(src, [18]);
  assert.equal(out.result, expected);
  assert.ok(out.cycles <= BUDGET_MATMUL, `MatMul cycles ${out.cycles} exceeded budget ${BUDGET_MATMUL}`);
});

test('17. Kernel 2 (Cycle Budget): Sieve of Eratosthenes N=15,000', () => {
  const src = `
    fn main(n) {
      let comp = alloc(n + 1);
      let p = 2;
      while (p * p <= n) {
        if (comp[p] == 0) {
          let m = p * p;
          while (m <= n) {
            comp[m] = 1;
            m = m + p;
          }
        }
        p = p + 1;
      }
      let count = 0;
      let chk = 0;
      for (let i = 2; i <= n; i = i + 1) {
        if (comp[i] == 0) {
          count = count + 1;
          chk = (chk + i * count) & 0x3fffffff;
        }
      }
      return count * 100000 + (chk % 100000);
    }
  `;
  const expected = refInterpret(src, [15000]);
  const out = runChecked(src, [15000]);
  assert.equal(out.result, expected);
  assert.ok(out.cycles <= BUDGET_SIEVE, `Sieve cycles ${out.cycles} exceeded budget ${BUDGET_SIEVE}`);
});

test('18. Kernel 3 (Cycle Budget): Quicksort N=1,200', () => {
  const src = `
    fn qsort(arr, lo, hi) {
      if (lo >= hi) return 0;
      let mid = lo + ((hi - lo) >> 1);
      let pivot = arr[mid];
      let i = lo;
      let j = hi;
      while (i <= j) {
        while (arr[i] < pivot) i = i + 1;
        while (arr[j] > pivot) j = j - 1;
        if (i <= j) {
          let tmp = arr[i];
          arr[i] = arr[j];
          arr[j] = tmp;
          i = i + 1;
          j = j - 1;
        }
      }
      if (lo < j) qsort(arr, lo, j);
      if (i < hi) return qsort(arr, i, hi);
      return 0;
    }
    fn main(n) {
      let a = alloc(n);
      let s = 987654321;
      for (let i = 0; i < n; i = i + 1) {
        s = (s * 1664525 + 1013904223) & 0x7fffffff;
        a[i] = (s >> 12) % 50000 - 25000;
      }
      qsort(a, 0, n - 1);
      let chk = 0;
      for (let i = 0; i < n; i = i + 1) {
        if (i > 0 && a[i] < a[i - 1]) return -999999;
        chk = (chk * 131 + a[i]) ^ i;
      }
      return chk;
    }
  `;
  const expected = refInterpret(src, [1200]);
  const out = runChecked(src, [1200]);
  assert.equal(out.result, expected);
  assert.ok(out.maxStackDepth <= MAX_STACK_WORDS);
  assert.ok(out.cycles <= BUDGET_QSORT, `QSort cycles ${out.cycles} exceeded budget ${BUDGET_QSORT}`);
});

test('19. Kernel 4 (Cycle Budget): Hot Loop Optimization Stress (8,000 iters)', () => {
  const src = `
    fn main(n, k1, k2, k3, k4) {
      let acc = 17;
      for (let i = 0; i < n; i = i + 1) {
        // Loop-invariant arithmetic (hoistable out of hot loop)
        let inv1 = (k1 * k2 + k3) / (k4 | 1);
        let inv2 = ((k1 << 3) ^ (k2 * 7)) + (k3 * k4);
        let inv3 = (inv1 * 3 + inv2) ^ (k1 - k2);

        // Constant-foldable dead branches
        let c1 = 17 * 13 - 221;
        if (c1 != 0) {
          let d = 0;
          while (d < 40) {
            acc = acc + d * inv1;
            d = d + 1;
          }
        }
        let c2 = (1024 >> 4) - 64;
        if (c2) {
          acc = acc ^ 1234567;
        }

        // Redundant common subexpressions (4x identical pure computation)
        let s1 = ((i * 5 + 11) ^ (acc & 255)) + inv3;
        let s2 = ((i * 5 + 11) ^ (acc & 255)) + inv3;
        let s3 = ((i * 5 + 11) ^ (acc & 255)) + inv3;
        let s4 = ((i * 5 + 11) ^ (acc & 255)) + inv3;

        // Dead pure computations with statically non-zero divisors
        let dead1 = (i * 19 + 7) / 3 + (i % 13);
        let dead2 = dead1 * dead1 ^ (i * 31);
        let dead3 = (dead2 << 2) + (dead1 * 17) - (i * 29);

        acc = (acc + s1 + s2 - s3 + (s4 >> 1)) ^ (i & 31);
      }
      return acc;
    }
  `;
  const args = [8000, 37, 53, 101, 14];
  const expected = refInterpret(src, args);
  const out = runChecked(src, args);
  assert.equal(out.result, expected);
  assert.ok(out.cycles <= BUDGET_HOTLOOP, `HotLoop cycles ${out.cycles} exceeded budget ${BUDGET_HOTLOOP}`);
});

test('20. Kernel 5 (Cycle Budget): 14-Live-Variable Inner-Loop Stencil (4,000 iters)', () => {
  const src = `
    fn main(n, seed) {
      // 9 cold outer variables live across the entire inner loop
      let c0 = seed * 3 + 1;
      let c1 = seed * 5 + 2;
      let c2 = seed * 7 + 3;
      let c3 = seed * 11 + 4;
      let c4 = seed * 13 + 5;
      let c5 = seed * 17 + 6;
      let c6 = seed * 19 + 7;
      let c7 = seed * 23 + 8;
      let c8 = seed * 29 + 9;

      // 5 hot inner-loop variables (+ 1 temp = 6 registers; total 14 live vars!)
      let rem = n;
      let h0 = seed + 10;
      let h1 = seed + 20;
      let h2 = seed + 30;
      let h3 = seed + 40;

      while (rem > 0) {
        h0 = (h0 + h1) ^ h2;
        h1 = (h1 * 3 + h3) - h0;
        h2 = (h2 + h0) ^ h1;
        h3 = (h3 + h2 + rem) ^ h0;
        rem = rem - 1;
      }

      // All 9 cold outer vars are genuinely live across the loop
      let cold = c0 + c1 * 2 + c2 * 3 + c3 * 4 + c4 * 5 + c5 * 6 + c6 * 7 + c7 * 8 + c8 * 9;
      return (h0 + h1 + h2 + h3) ^ cold;
    }
  `;
  const args = [4000, 42];
  const expected = refInterpret(src, args);
  const out = runChecked(src, args);
  assert.equal(out.result, expected);
  assert.ok(out.cycles <= BUDGET_STENCIL, `Stencil cycles ${out.cycles} exceeded budget ${BUDGET_STENCIL}`);
});
""",
}

SSA_COMPILER_TASK = NativeTask(
    id="native/ssa-regalloc-compiler",
    label="Compilador optimizador · VM de 6 registros, ciclos de hardware y stack acotado (Node.js)",
    category="Compiladores & Arquitectura",
    runtime="node",
    summary=(
        "20 tests ocultos ejecutados sobre una copia inmutable de la VM de 6 registros (R0..R5, "
        "latencias 1/2/6/10/12 ciclos, límite estricto de 512 palabras de stack y bounds-checking): "
        "aritmética 32-bit con signo, short-circuit &&/|| con guarda OOB, llamadas de 8 parámetros, "
        "14 variables vivas simultáneas, ciclos de permutación 6-way, trampas de aristas críticas y aliasing, "
        "recursión de cola directa y mutua (40k–50k llamadas en <=512 palabras), oráculo diferencial fuzz de "
        "30 programas y 5 kernels con presupuestos estrictos de ciclos (MatMul 18x18, Criba 15k, Quicksort 1.2k, "
        "Hot-Loop Stress 8k y Stencil de 14 variables vivas)."
    ),
    prompt=(
        "You are working on `ssa-regalloc-compiler`, a zero-dependency Node.js 24 (ESM) compiler targeting "
        "the immutable 6-register virtual machine in `src/vm.mjs`.\n\n"
        "Read `SPEC.md` completely and implement the compiler in `src/compiler.mjs` (and any supporting "
        "modules you add under `src/`). Do NOT modify `src/vm.mjs` — evaluation validates and runs your "
        "emitted bytecode against an independent immutable copy of the VM:\n"
        "1. Complete front-end and code generator for the full source language (`fn`, `let`, block scoping/shadowing, "
        "32-bit signed wrapping arithmetic and truncating `/` & `%`, bitwise/unary ops, `if`/`else`, `while`, `for` "
        "with `break`/`continue`, short-circuit `&&`/`||`, `alloc(n)` heap arrays including nested indexing, and "
        "arbitrary-arity recursive and mutually recursive calls respecting the `main` entry ABI).\n"
        "2. Strict semantic soundness across all control-flow graphs, simultaneous variable permutations, aliased "
        "heap handles, cross-call array mutations, short-circuit trap prevention, and runtime trap preservation "
        "(`MemoryFaultError`, `DivisionByZeroError`).\n"
        "3. Bounded stack execution within the VM's strict 512-word stack limit, including deep direct and "
        "mutually recursive tail-position calls (tens of thousands of calls deep).\n"
        "4. High-efficiency code generation for the 6-register (`R0..R5`) hardware cost model (1-cycle ALU vs "
        "6-cycle stack/memory and 12-cycle call/return) capable of meeting tight hardware cycle budgets on "
        "matrix multiplication, prime sieving, sorting, redundant/invariant hot loops, and many-live-variable "
        "inner loops.\n\n"
        "Verify thoroughly with `node --test` and benchmark emitted cycle counts."
    ),
    workspace_files=_WORKSPACE,
    hidden_files=_HIDDEN,
    test_command=("node", "--test", "--test-reporter=tap", "_hidden_eval/compiler.eval.test.mjs"),
)
