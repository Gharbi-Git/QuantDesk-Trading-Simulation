/// <reference types="node" />>
import { defineConfig, type Plugin } from 'vite'
import react from '@vitejs/plugin-react'

import { readFileSync } from 'node:fs'
import { resolve } from 'node:path'
import { fileURLToPath } from 'node:url'

import Ajv2020 from 'ajv/dist/2020.js'
import addFormats from 'ajv-formats'
import standaloneCode from 'ajv/dist/standalone/index.js'

import { build as bundle } from 'esbuild'

const apiTarget = 'http://127.0.0.1:5144'

const webRoot = fileURLToPath(
  new URL('.', import.meta.url),
)

const schemaRoot = resolve(
  webRoot,
  '../../contracts/json-schema',
)

const apiSchemaId =
  'https://quantdesk.invalid/contracts/json-schema/api/v1/'

const schemaFiles = [
  'strategy/v1/research-execution-common.schema.json',
  'strategy/v1/research-execution-output-common.schema.json',
  'api/v1/research-execution-event.schema.json',
  'api/v1/research-execution-event-page.schema.json',
  'api/v1/research-execution-result.schema.json',
] as const

// ============================================================
// Compile trusted repository schemas at build time.
//
// No browser-side schema compilation.
// No runtime download of remote schemas.
// No modifications to the authoritative QEC contracts.
// ============================================================

function quantDeskQecValidators(): Plugin {
  const moduleId =
    'virtual:quantdesk-qec-validators'

  const resolvedModuleId =
    `\0${moduleId}`

  return {
    name: 'quantdesk-qec-validators',

    resolveId(id) {
      if (id === moduleId) {
        return resolvedModuleId
      }
    },

    async load(id) {
      if (id !== resolvedModuleId) {
        return
      }

      const ajv = new Ajv2020({
        strict: false,

        strictNumbers: true,

        ownProperties: true,

        validateFormats: true,

        allErrors: false,

        coerceTypes: false,

        useDefaults: false,

        removeAdditional: false,

        code: {
          source: true,
          esm: true,
        },
      })

      // QEC currently uses the date-time format.
      addFormats(ajv, ['date-time'])

      for (const relativePath of schemaFiles) {
        const path = resolve(
          schemaRoot,
          relativePath,
        )

        this.addWatchFile(path)

        const schema = JSON.parse(
          readFileSync(path, 'utf8'),
        )

        ajv.addSchema(schema)
      }

      const generated = standaloneCode(ajv, {
        event: `${apiSchemaId}research-execution-event.schema.json`,

        page: `${apiSchemaId}research-execution-event-page.schema.json`,

        result: `${apiSchemaId}research-execution-result.schema.json`,
      })

      // Bundle the standalone validator's runtime helpers.
      // The actual Ajv schema compiler is not imported
      // by the resulting browser module.

      const bundled = await bundle({
        stdin: {
          contents: generated,

          resolveDir: webRoot,

          sourcefile: 'qec-validators.mjs',

          loader: 'js',
        },

        bundle: true,

        write: false,

        platform: 'browser',

        format: 'esm',

        target: 'es2022',

        legalComments: 'inline',
      })

      const output = bundled.outputFiles[0]

      if (!output) {
        throw new Error(
          'QEC validator compilation produced no output.',
        )
      }

      return output.text
    },
  }
}

// ============================================================
// Existing frontend configuration and API proxy
// ============================================================

export default defineConfig({
  plugins: [
    react(),
    quantDeskQecValidators(),
  ],

  server: {
    host: '127.0.0.1',

    port: 5173,

    strictPort: true,

    proxy: {
      '/api': {
        target: apiTarget,
        changeOrigin: true,
      },

      '/auth': {
        target: apiTarget,
        changeOrigin: true,
      },

      '/health': {
        target: apiTarget,
        changeOrigin: true,
      },

      '/hubs': {
        target: apiTarget,
        changeOrigin: true,
        ws: true,
      },
    },
  },
})
