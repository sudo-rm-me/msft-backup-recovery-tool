import { describe, expect, it } from 'vitest'
import { parseDomainMap } from './domainMap'

describe('parseDomainMap', () => {
  it('accepts =, -> and → separators and lower-cases both sides', () => {
    expect(parseDomainMap('Contoso.com = contoso-new.onmicrosoft.com\nfabrikam.com->Fabrikam.net\r\na.com → b.com')).toEqual({
      map: { 'contoso.com': 'contoso-new.onmicrosoft.com', 'fabrikam.com': 'fabrikam.net', 'a.com': 'b.com' },
    })
  })

  it('ignores blank lines and returns no map for empty input', () => {
    expect(parseDomainMap('')).toEqual({ map: undefined })
    expect(parseDomainMap('\n   \n')).toEqual({ map: undefined })
  })

  it.each(['contoso.com', 'contoso.com =', '= new.com', 'a.com = b.com = c.com'])('rejects %j', (line) => {
    const r = parseDomainMap(line)
    expect(r.map).toBeUndefined()
    expect(r.error).toContain(line.trim())
  })
})
