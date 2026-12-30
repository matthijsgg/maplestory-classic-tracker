// Reads an upload body with the contract's size caps enforced while reading: at most 64 KB on the wire when gzipped,
// at most 256 KB once decompressed. Nothing beyond a cap is ever buffered.

export const MAX_COMPRESSED = 64 * 1024;
export const MAX_DECOMPRESSED = 256 * 1024;

export class BodyError extends Error {
  constructor(
    readonly status: 400 | 413,
    message: string,
  ) {
    super(message);
  }
}

const tooLarge = () => new BodyError(413, "too large");

/** Reads a stream into one buffer, refusing (and cancelling the stream) past `cap` bytes. */
async function readCapped(stream: ReadableStream<Uint8Array>, cap: number, onError: () => BodyError): Promise<Uint8Array> {
  const reader = stream.getReader();
  const chunks: Uint8Array[] = [];
  let total = 0;
  for (;;) {
    let result: ReadableStreamReadResult<Uint8Array>;
    try {
      result = await reader.read();
    } catch {
      throw onError();
    }
    if (result.done) break;
    total += result.value.byteLength;
    if (total > cap) {
      await reader.cancel().catch(() => {});
      throw tooLarge();
    }
    chunks.push(result.value);
  }
  if (chunks.length === 1) return chunks[0]!;
  const out = new Uint8Array(total);
  let at = 0;
  for (const c of chunks) {
    out.set(c, at);
    at += c.byteLength;
  }
  return out;
}

async function gunzipCapped(compressed: Uint8Array, cap: number): Promise<Uint8Array> {
  const ds = new DecompressionStream("gzip");
  const writer = ds.writable.getWriter();
  // Not awaited before reading: the write only completes as the output is read (backpressure).
  void writer
    .write(compressed)
    .then(() => writer.close())
    .catch(() => {});
  return readCapped(ds.readable, cap, () => new BodyError(400, "bad gzip"));
}

/**
 * The parsed JSON body of an upload. `gzip`: Content-Encoding must be gzip unless `allowPlain`.
 * Throws BodyError (400 bad encoding, gzip, UTF-8 or JSON; 413 too large).
 */
export async function readJsonBody(request: Request, allowPlain: boolean): Promise<unknown> {
  const encoding = (request.headers.get("Content-Encoding") ?? "").trim().toLowerCase();
  const gzip = encoding === "gzip";
  if (!gzip) {
    if (encoding !== "" && encoding !== "identity") throw new BodyError(400, "unsupported Content-Encoding");
    if (!allowPlain) throw new BodyError(400, "Content-Encoding: gzip required");
  }
  const wireCap = gzip ? MAX_COMPRESSED : MAX_DECOMPRESSED;
  const declared = request.headers.get("Content-Length");
  if (declared !== null && Number(declared) > wireCap) throw tooLarge();
  if (request.body === null) throw new BodyError(400, "empty body");

  let bytes = await readCapped(request.body, wireCap, () => new BodyError(400, "body could not be read"));
  if (gzip) bytes = await gunzipCapped(bytes, MAX_DECOMPRESSED);
  if (bytes.byteLength === 0) throw new BodyError(400, "empty body");

  let text: string;
  try {
    text = new TextDecoder("utf-8", { fatal: true }).decode(bytes);
  } catch {
    throw new BodyError(400, "body is not UTF-8");
  }
  try {
    return JSON.parse(text);
  } catch {
    throw new BodyError(400, "bad JSON");
  }
}

/** A small plain-JSON body (admin requests), at most `cap` bytes. */
export async function readSmallJson(request: Request, cap = 1024): Promise<unknown> {
  if (request.body === null) throw new BodyError(400, "empty body");
  const bytes = await readCapped(request.body, cap, () => new BodyError(400, "body could not be read"));
  try {
    return JSON.parse(new TextDecoder("utf-8", { fatal: true }).decode(bytes));
  } catch {
    throw new BodyError(400, "bad JSON");
  }
}
