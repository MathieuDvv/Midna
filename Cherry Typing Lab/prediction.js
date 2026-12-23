"use strict";

const decoder = new TextDecoder();
let model;
let data;
let revision = 0;
let text = "";
let tryCorrection = false;
let lastResult = "";

const timestamp = () => Math.floor(performance.now());

function field() {
  const length = model.web_length();
  const selection = model.web_selection();
  const full = decoder.decode(new Uint8Array(model.memory.buffer, model.web_text(), length));
  return { typed: full.slice(0, length - selection), suffix: full.slice(length - selection) };
}

function sync(next) {
  const previous = field().typed;
  const now = timestamp();
  if (next.startsWith(previous) && next.length - previous.length <= 8) {
    for (const char of next.slice(previous.length)) model.web_char(char.charCodeAt(0), now);
  } else if (previous.startsWith(next) && previous.length - next.length <= 8) {
    for (let i = next.length; i < previous.length; i++) model.web_key(0, now);
  } else {
    if (!model.web_open(...data)) throw new Error("Could not reset the model.");
    model.web_set_mode(1);
    for (const char of next) model.web_char(char.charCodeAt(0), now);
  }
}

function work() {
  const now = timestamp();
  for (let step = 0; step < 24 && model.web_work(now); step++) { }
  while (model.web_trace_take()) { }
  const { typed, suffix } = field();
  let correction = null;
  if (tryCorrection && typed !== text) {
    tryCorrection = false;
    const word = text.match(/[A-Za-z]+ $/);
    if (word && typed.startsWith(text.slice(0, word.index))) {
      const replacement = typed.slice(word.index);
      if (/^[A-Za-z]+ $/.test(replacement)) {
        correction = { length: word[0].length, replacement };
        text = typed;
      }
    }
  }
  const count = text ? model.web_light() : 0;
  const letters = new Uint8Array(model.memory.buffer, model.web_light_letters(), count);
  const keys = Array.from(letters, (letter) => String.fromCharCode(97 + letter));
  const completion = typed === text ? suffix : "";
  const signature = JSON.stringify([revision, keys, completion]);
  if (correction || signature !== lastResult) {
    postMessage({ revision, keys, completion, correction });
    lastResult = signature;
  }
}

self.onmessage = ({ data: input }) => {
  if (!model) return;
  if (input.dismiss) {
    model.web_key(4, timestamp());
  } else {
    revision = input.revision;
    text = input.text;
    tryCorrection = input.tryCorrection;
    sync(text);
  }
  work();
};

async function load() {
  const files = await Promise.all(["keyboard.wasm", "model.bin", "words.bin", "guard.bin"].map(async (name) => {
    const response = await fetch("/" + name);
    if (!response.ok) throw new Error("Could not load " + name);
    return response.arrayBuffer();
  }));
  model = (await WebAssembly.instantiate(files[0], {})).instance.exports;
  model._initialize();
  data = files.slice(1).map((buffer) => {
    const ptr = model.web_alloc(buffer.byteLength);
    new Uint8Array(model.memory.buffer, ptr, buffer.byteLength).set(new Uint8Array(buffer));
    return ptr;
  });
  if (!model.web_open(...data)) throw new Error("The model could not initialise.");
  model.web_set_mode(1);
  postMessage({ ready: true });
  setInterval(work, 12);
}

load().catch((error) => postMessage({ error: error.message }));
