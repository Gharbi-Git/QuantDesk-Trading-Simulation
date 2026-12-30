export function brandfetchLogoUrl(
  isin: string | null | undefined,
  clientId: string | undefined
): string | null {
  const id = clientId?.trim()

  if (
    !id ||
    id.length > 128 ||
    !isin ||
    !/^[A-Z]{2}[A-Z0-9]{9}[0-9]$/.test(isin)
  ) {
    return null
  }

  const url = new URL(
    `https://cdn.brandfetch.io/isin/${isin}/w/64/h/64/fallback/404/icon.png`
  )

  url.searchParams.set('c', id)

  return url.toString()
}