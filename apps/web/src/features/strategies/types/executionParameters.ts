import type {
  ExecutionParameters,
  ExecutionParameterValue,
} from '../api/researchRunConfigurationCatalog'

export const EXECUTION_PARAMETER_LIMITS = {
  documentBytes: 64 * 1024,
  depth: 16,
  nodes: 2048,
  containerItems: 128,
  propertyNameBytes: 128,
  stringBytes: 8192,
  numberTokenLength: 128,
  safeNumber: Number.MAX_SAFE_INTEGER,
} as const

const encoder = new TextEncoder()

function fail(message: string): never {
  throw new Error(message)
}

function byteLength(value: string): number {
  return encoder.encode(value).length
}

// Reject unpaired UTF-16 surrogates, including
// those produced by escaped JSON Unicode values.

function validateUnicode(value: string): void {
  for (const character of value) {
    if (
      character.length === 1
      && character.charCodeAt(0) >= 0xd800
      && character.charCodeAt(0) <= 0xdfff
    ) {
      fail('Invalid Unicode surrogate in execution parameters.')
    }
  }
}

// Normalize a decimal token without converting it
// to a JavaScript floating-point number.
//
// Examples:
// 1.25e2 -> 125e0
// 0.0010 -> 1e-3

function normalizeDecimal(token: string): string {
  const negative = token.startsWith('-')

  const unsigned =
    negative ? token.slice(1) : token

  const [mantissa, exponent = '0'] =
    unsigned.toLowerCase().split('e')

  const [whole, fraction = ''] =
    mantissa.split('.')

  let power =
    BigInt(exponent) - BigInt(fraction.length)

  let digits =
    (whole + fraction).replace(/^0+/, '')

  if (!digits) {
    return '0'
  }

  const trimmed =
    digits.replace(/0+$/, '')

  power += BigInt(
    digits.length - trimmed.length,
  )

  digits = trimmed

  return `${negative ? '-' : ''}${digits}e${power}`
}

function validateNumber(token: string): number {
  if (
    token.length
    > EXECUTION_PARAMETER_LIMITS.numberTokenLength
  ) {
    fail('The numeric token exceeds 128 characters.')
  }

  const value = Number(token)

  if (!Number.isFinite(value)) {
    fail('Execution parameter numbers must be finite.')
  }

  if (
    Math.abs(value)
    > EXECUTION_PARAMETER_LIMITS.safeNumber
  ) {
    fail(
      'The number exceeds the QEC safe numeric range. '
      + 'Use a string for exact large values.',
    )
  }

  const serialized = JSON.stringify(value)

  if (
    normalizeDecimal(token)
    !== normalizeDecimal(serialized)
  ) {
    fail(
      'The number would lose decimal precision during serialization. '
      + 'Use a string when exact precision is required.',
    )
  }

  if (Object.is(value, -0)) {
    fail(
      'Negative zero cannot be preserved by the current JSON transport.',
    )
  }

  // Preserve the distinction between integer and
  // floating-point JSON tokens for Python consumers.

  const inputIsFloat = /[.eE]/.test(token)

  const outputIsFloat = /[.eE]/.test(serialized)

  if (inputIsFloat !== outputIsFloat) {
    fail(
      'The current JSON transport would change this number '
      + 'between integer and floating-point representation. '
      + 'Use an integer or an exact string instead.',
    )
  }

  return value
}

// ============================================================
// Parse and validate a complete parameter document
// ============================================================

export function parseExecutionParameters(
  text: string,
): ExecutionParameters {
  validateUnicode(text)

  if (
    byteLength(text)
    > EXECUTION_PARAMETER_LIMITS.documentBytes
  ) {
    fail('The parameter document exceeds 64 KiB.')
  }

  let position = 0
  let nodeCount = 0

  // Python may serialize a single-digit exponent
  // with an additional leading zero.

  let exponentPaddingBytes = 0

  const stringToken =
    /"(?:[^"\\\u0000-\u001f]|\\(?:["\\/bfnrt]|u[0-9a-fA-F]{4}))*"/y

  const numberToken =
    /-?(?:0|[1-9]\d*)(?:\.\d+)?(?:[eE][+-]?\d+)?/y

  function whitespace(): void {
    while (
      position < text.length
      && /[ \t\r\n]/.test(text[position])
    ) {
      position++
    }
  }

  function consume(character: string): boolean {
    whitespace()

    if (text[position] !== character) {
      return false
    }

    position++
    return true
  }

  function requireCharacter(
    character: string,
  ): void {
    if (!consume(character)) {
      fail(
        `Expected "${character}" at character ${position + 1}.`,
      )
    }
  }

  function readString(
    maximumBytes: number,
    label: string,
  ): string {
    whitespace()

    stringToken.lastIndex = position

    const match = stringToken.exec(text)

    if (!match) {
      return fail(
        `Invalid JSON string at character ${position + 1}.`,
      )
    }

    position = stringToken.lastIndex

    const value =
      JSON.parse(match[0]) as string

    validateUnicode(value)

    if (byteLength(value) > maximumBytes) {
      fail(`${label} exceeds its UTF-8 byte limit.`)
    }

    return value
  }

  function readObject(
    depth: number,
  ): ExecutionParameters {
    requireCharacter('{')

    const entries:
      [string, ExecutionParameterValue][] = []

    const keys = new Set<string>()

    if (consume('}')) {
      return {}
    }

    while (true) {
      if (
        entries.length
        >= EXECUTION_PARAMETER_LIMITS.containerItems
      ) {
        fail('A parameter object exceeds 128 properties.')
      }

      const key = readString(
        EXECUTION_PARAMETER_LIMITS.propertyNameBytes,
        'Parameter property name',
      )

      if (keys.has(key)) {
        fail(`Duplicate parameter property: "${key}".`)
      }

      keys.add(key)

      requireCharacter(':')

      entries.push([
        key,
        readValue(depth + 1),
      ])

      if (consume('}')) {
        break
      }

      requireCharacter(',')
    }

    // Avoid invoking prototype setters for keys
    // such as "__proto__".

    return Object.fromEntries(entries)
  }

  function readArray(
    depth: number,
  ): ExecutionParameterValue[] {
    requireCharacter('[')

    const items: ExecutionParameterValue[] = []

    if (consume(']')) {
      return items
    }

    while (true) {
      if (
        items.length
        >= EXECUTION_PARAMETER_LIMITS.containerItems
      ) {
        fail('A parameter array exceeds 128 items.')
      }

      items.push(readValue(depth + 1))

      if (consume(']')) {
        break
      }

      requireCharacter(',')
    }

    return items
  }

  function readValue(
    depth: number,
  ): ExecutionParameterValue {
    whitespace()

    if (
      depth > EXECUTION_PARAMETER_LIMITS.depth
    ) {
      fail('Execution parameters exceed their maximum depth.')
    }

    nodeCount++

    if (
      nodeCount > EXECUTION_PARAMETER_LIMITS.nodes
    ) {
      fail('Execution parameters exceed their maximum node count.')
    }

    switch (text[position]) {
      case '{':
        return readObject(depth)

      case '[':
        return readArray(depth)

      case '"':
        return readString(
          EXECUTION_PARAMETER_LIMITS.stringBytes,
          'Parameter string',
        )
    }

    if (text.startsWith('true', position)) {
      position += 4
      return true
    }

    if (text.startsWith('false', position)) {
      position += 5
      return false
    }

    if (text.startsWith('null', position)) {
      position += 4
      return null
    }

    numberToken.lastIndex = position

    const match = numberToken.exec(text)

    if (match) {
      position = numberToken.lastIndex

      const value = validateNumber(match[0])

      if (/e[+-]\d$/.test(JSON.stringify(value))) {
        exponentPaddingBytes++
      }

      return value
    }

    return fail(
      `Invalid JSON value at character ${position + 1}.`,
    )
  }

  whitespace()

  if (text[position] !== '{') {
    fail('Execution parameters must be a JSON object.')
  }

  const result =
    readValue(0) as ExecutionParameters

  whitespace()

  if (position !== text.length) {
    fail('Unexpected content after the parameter object.')
  }

  const serializedBytes =
    byteLength(JSON.stringify(result))

  if (
    serializedBytes + exponentPaddingBytes
    > EXECUTION_PARAMETER_LIMITS.documentBytes
  ) {
    fail('The serialized parameter document exceeds 64 KiB.')
  }

  return result
}

export function validateExecutionParameters(
  text: string,
): string | null {
  try {
    parseExecutionParameters(text)

    return null
  } catch (error) {
    return error instanceof Error
      ? error.message
      : 'Invalid execution parameters.'
  }
}