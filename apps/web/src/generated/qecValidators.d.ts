
declare module 'virtual:quantdesk-qec-validators' {
  export function event(
    value: unknown,
  ): boolean

  export function page(
    value: unknown,
  ): boolean

  export function result(
    value: unknown,
  ): boolean
}
