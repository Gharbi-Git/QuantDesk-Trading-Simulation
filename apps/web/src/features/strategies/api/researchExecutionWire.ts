
export const QEC_MAX_RESPONSE_BYTES =
  2 * 1024 * 1024

export const QEC_MAX_RESULT_BYTES =
  1024 * 1024

export const QEC_MAX_ERROR_BYTES =
  128 * 1024

const MAX_NUMBER_TOKEN_LENGTH = 128

const MAX_JSON_DEPTH = 64

const MAX_JSON_NODES = 250_000

const encoder = new TextEncoder()

// ============================================================
// 1. Wire validation errors
// ============================================================

export class QecWireError extends Error {
  readonly code: string

  constructor(code: string) {
    super(`Invalid QEC JSON wire: ${code}.`)

    this.name = 'QecWireError'
    this.code = code
  }
}

function requireWire(
  condition: unknown,
  code: string,
): asserts condition {
  if (!condition) {
    throw new QecWireError(code)
  }
}

// ============================================================
// 2. Exact decimal normalization
// ============================================================

// Represent mathematical decimal values using
// normalized digits and an exact integer exponent.
//
// This does not perform financial arithmetic.
// It compares original numeric tokens with the
// shortest round-trip representation of binary64.

function normalizeDecimal(
  token: string,
): string {
  const [mantissa, exponent = '0'] =
    token.toLowerCase().split('e')

  const negative =
    mantissa.startsWith('-')

  const unsigned = negative
    ? mantissa.slice(1)
    : mantissa

  const [whole, fraction = ''] =
    unsigned.split('.')

  let digits = (
    whole + fraction
  ).replace(/^0+/, '')

  if (digits.length === 0) {
    return '0'
  }

  let power =
    BigInt(exponent)
    - BigInt(fraction.length)

  const trimmed =
    digits.replace(/0+$/, '')

  power += BigInt(
    digits.length - trimmed.length,
  )

  digits = trimmed

  return (
    `${negative ? '-' : ''}`
    + `${digits}e${power}`
  )
}

// ============================================================
// 3. Numeric token validation
// ============================================================

function validateNumberToken(
  token: string,
): void {
  requireWire(
    token.length <= MAX_NUMBER_TOKEN_LENGTH,
    'NUMBER_TOKEN_LIMIT',
  )

  const approximate = Number(token)

  requireWire(
    Number.isFinite(approximate)
    && Math.abs(approximate)
      <= Number.MAX_SAFE_INTEGER,
    'NUMBER_RANGE',
  )

  const exact =
    normalizeDecimal(token)

  const roundTrip =
    normalizeDecimal(
      approximate.toString(),
    )

  requireWire(
    exact === roundTrip,
    'NUMBER_PRECISION',
  )
}

// ============================================================
// 4. Unicode scalar validation
// ============================================================

function validateUnicode(
  value: string,
): void {
  for (
    let index = 0;
    index < value.length;
    index++
  ) {
    const unit = value.charCodeAt(index)

    if (
      unit >= 0xd800
      && unit <= 0xdbff
    ) {
      const next =
        value.charCodeAt(index + 1)

      requireWire(
        Number.isFinite(next)
        && next >= 0xdc00
        && next <= 0xdfff,
        'INVALID_UNICODE',
      )

      index++
    } else {
      requireWire(
        unit < 0xdc00
        || unit > 0xdfff,
        'INVALID_UNICODE',
      )
    }
  }
}

// ============================================================
// 5. Bounded JSON lexical validation
// ============================================================

// Validate the original JSON text before invoking
// JSON.parse on the complete document.
//
// JSON.parse is used for individual string tokens
// only, allowing duplicate keys to be compared
// after JSON escape decoding.

class QecJsonScanner {
  private position = 0

  private nodes = 0

  private readonly numberPattern =
    /-?(?:0|[1-9][0-9]*)(?:\.[0-9]+)?(?:[eE][+-]?[0-9]+)?/y

  constructor(
    private readonly text: string,
  ) {}

  validate(): void {
    this.readValue(0)

    this.skipWhitespace()

    requireWire(
      this.position === this.text.length,
      'INVALID_JSON',
    )
  }

  private skipWhitespace(): void {
    while (
      this.position < this.text.length
    ) {
      const character =
        this.text[this.position]

      if (
        character !== ' '
        && character !== '\n'
        && character !== '\r'
        && character !== '\t'
      ) {
        return
      }

      this.position++
    }
  }

  private consume(
    character: string,
  ): boolean {
    this.skipWhitespace()

    if (
      this.text[this.position]
      !== character
    ) {
      return false
    }

    this.position++

    return true
  }

  private expect(
    character: string,
  ): void {
    requireWire(
      this.consume(character),
      'INVALID_JSON',
    )
  }

  private readValue(
    depth: number,
  ): void {
    this.skipWhitespace()

    this.nodes++

    requireWire(
      this.nodes <= MAX_JSON_NODES,
      'JSON_NODE_LIMIT',
    )

    requireWire(
      depth <= MAX_JSON_DEPTH,
      'JSON_DEPTH_LIMIT',
    )

    const character =
      this.text[this.position]

    switch (character) {
      case '{':
        this.readObject(depth)
        return

      case '[':
        this.readArray(depth)
        return

      case '"':
        this.readString()
        return

      case 't':
        this.readLiteral('true')
        return

      case 'f':
        this.readLiteral('false')
        return

      case 'n':
        this.readLiteral('null')
        return
    }

    if (
      this.text.startsWith(
        'NaN',
        this.position,
      )
      || this.text.startsWith(
        'Infinity',
        this.position,
      )
      || this.text.startsWith(
        '-Infinity',
        this.position,
      )
    ) {
      throw new QecWireError(
        'NONFINITE_NUMBER',
      )
    }

    this.readNumber()
  }

  private readLiteral(
    literal: string,
  ): void {
    requireWire(
      this.text.startsWith(
        literal,
        this.position,
      ),
      'INVALID_JSON',
    )

    this.position += literal.length
  }

  private readNumber(): void {
    this.numberPattern.lastIndex =
      this.position

    const match =
      this.numberPattern.exec(
        this.text,
      )

    requireWire(
      match !== null,
      'INVALID_JSON',
    )

    validateNumberToken(match[0])

    this.position =
      this.numberPattern.lastIndex
  }

  private readString(): string {
    this.skipWhitespace()

    requireWire(
      this.text[this.position] === '"',
      'INVALID_JSON',
    )

    const start = this.position

    this.position++

    while (
      this.position < this.text.length
    ) {
      const character =
        this.text[this.position]

      this.position++

      if (character === '\\') {
        requireWire(
          this.position < this.text.length,
          'INVALID_JSON',
        )

        // JSON.parse below validates the exact
        // escape sequence, including \u escapes.

        this.position++

        continue
      }

      if (character === '"') {
        const token =
          this.text.slice(
            start,
            this.position,
          )

        let value: string

        try {
          value = JSON.parse(token)
        } catch {
          throw new QecWireError(
            'INVALID_JSON',
          )
        }

        validateUnicode(value)

        return value
      }
    }

    throw new QecWireError(
      'INVALID_JSON',
    )
  }

  private readObject(
    depth: number,
  ): void {
    this.expect('{')

    if (this.consume('}')) {
      return
    }

    const keys = new Set<string>()

    while (true) {
      const key = this.readString()

      requireWire(
        !keys.has(key),
        'DUPLICATE_KEY',
      )

      keys.add(key)

      this.expect(':')

      this.readValue(depth + 1)

      if (this.consume('}')) {
        return
      }

      this.expect(',')
    }
  }

  private readArray(
    depth: number,
  ): void {
    this.expect('[')

    if (this.consume(']')) {
      return
    }

    while (true) {
      this.readValue(depth + 1)

      if (this.consume(']')) {
        return
      }

      this.expect(',')
    }
  }
}

// ============================================================
// 6. Strict QEC JSON decoding
// ============================================================

export function parseQecJson(
  text: string,
  maxBytes = QEC_MAX_RESPONSE_BYTES,
): unknown {
  requireWire(
    Number.isSafeInteger(maxBytes)
    && maxBytes > 0,
    'INVALID_WIRE_LIMIT',
  )

  requireWire(
    text.length <= maxBytes
    && encoder.encode(text).byteLength
      <= maxBytes,
    'WIRE_BYTES',
  )

  new QecJsonScanner(text).validate()

  // All original numeric tokens, duplicate keys,
  // Unicode strings and structural limits have
  // been checked before complete JSON decoding.

  try {
    const value: unknown =
      JSON.parse(text)

    return value
  } catch {
    throw new QecWireError(
      'INVALID_JSON',
    )
  }
}

// ============================================================
// 7. Bounded HTTP response reading
// ============================================================

// Read the decoded HTTP entity incrementally.
//
// Do not rely on Content-Length, which may be
// absent or describe a compressed representation.

export async function readQecResponse(
  response: Response,
  maxBytes = QEC_MAX_RESPONSE_BYTES,
  signal?: AbortSignal,
): Promise<unknown> {
  requireWire(
    Number.isSafeInteger(maxBytes)
    && maxBytes > 0,
    'INVALID_WIRE_LIMIT',
  )

  signal?.throwIfAborted()

  requireWire(
    response.body !== null,
    'INVALID_JSON',
  )

  const reader =
    response.body.getReader()

  const decoder = new TextDecoder(
    'utf-8',
    {
      fatal: true,

      // Preserve a BOM so the strict JSON
      // scanner rejects it rather than hiding it.
      ignoreBOM: true,
    },
  )

  const chunks: string[] = []

  let received = 0

  let completed = false

  const onAbort = () => {
    void reader.cancel().catch(() => {})
  }

  signal?.addEventListener(
    'abort',
    onAbort,
    { once: true },
  )

  try {
    while (true) {
      signal?.throwIfAborted()

      const part = await reader.read()

      signal?.throwIfAborted()

      if (part.done) {
        completed = true

        break
      }

      received += part.value.byteLength

      requireWire(
        received <= maxBytes,
        'WIRE_BYTES',
      )

      try {
        chunks.push(
          decoder.decode(
            part.value,
            { stream: true },
          ),
        )
      } catch {
        throw new QecWireError(
          'INVALID_JSON',
        )
      }
    }

    try {
      chunks.push(decoder.decode())
    } catch {
      throw new QecWireError(
        'INVALID_JSON',
      )
    }

    signal?.throwIfAborted()

    return parseQecJson(
      chunks.join(''),
      maxBytes,
    )
  } finally {
    signal?.removeEventListener(
      'abort',
      onAbort,
    )

    if (!completed) {
      void reader.cancel().catch(() => {})
    }

    reader.releaseLock()
  }
}
