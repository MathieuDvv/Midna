"""Pack a makes-sense typing model as signed bytes for Midna (KeyboardNetwork.cs). Needs numpy.

    python pack_model.py <folder with config.json and model.safetensors> model-s2.bin

The rounding is the one the keyboard firmware uses. MKS2 is the firmware's MKS1 with two bytes for each size,
because MKS1 cannot describe a layer wider than 255.
"""
import json
import struct
import sys
from pathlib import Path

import numpy


def quantize(tensor):
    """The step and signed bytes that round `tensor` with the least squared error."""
    largest = float(numpy.abs(tensor).max()) or 1e-12
    best = None
    for clip in range(10, 21):
        step = clip / 20 * largest / 127
        numbers = numpy.clip(numpy.round(tensor / step), -127, 127)
        error = float(((numbers * step - tensor) ** 2).sum())
        if best is None or error < best[0]:
            best = error, step, numbers.astype(numpy.int8)
    return best[1:]


def main():
    source, target = Path(sys.argv[1]), Path(sys.argv[2])
    config = json.loads((source / "config.json").read_text())
    data = (source / "model.safetensors").read_bytes()
    size = struct.unpack("<Q", data[:8])[0]
    entries = json.loads(data[8:8 + size])
    if not config["tie_word_embeddings"] or config["num_key_value_heads"] != config["num_attention_heads"]:
        raise SystemExit("This is not a makes-sense typing model.")

    names = ["embed_tokens"]
    for layer in range(config["num_hidden_layers"]):
        names += [f"layers.{layer}.{part}" for part in (
            "input_layernorm", "self_attn.q_proj", "self_attn.k_proj", "self_attn.v_proj", "self_attn.o_proj",
            "post_attention_layernorm", "mlp.gate_proj", "mlp.up_proj", "mlp.down_proj")]
    names.append("norm")

    out = bytearray(b"MKS2" + struct.pack(
        "<6Hf", config["vocab_size"], config["hidden_size"], config["num_hidden_layers"], config["num_attention_heads"],
        config["intermediate_size"], config["max_position_embeddings"], config["rope_parameters"]["rope_theta"]))
    for name in names:
        entry = entries.pop(f"model.{name}.weight")
        if entry["dtype"] != "F32":
            raise SystemExit(f"{name} is {entry['dtype']}, not F32.")
        start, end = entry["data_offsets"]
        step, numbers = quantize(numpy.frombuffer(data[8 + size + start:8 + size + end], "<f4"))
        out += struct.pack("<f", step) + numbers.tobytes()
    entries.pop("__metadata__", None)
    if entries:
        raise SystemExit(f"Unexpected weights: {', '.join(entries)}")
    target.write_bytes(out)
    print(f"{len(out):,} bytes -> {target}")


if __name__ == "__main__":
    main()
