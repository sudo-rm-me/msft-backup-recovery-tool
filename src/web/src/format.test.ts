import { describe, expect, it } from 'vitest'
import { fmtBytes, terminal } from './api'
import { mix } from './theme'

describe('fmtBytes', () => {
  it.each([
    [null, '—'], [undefined, '—'], [0, '0 B'], [1023, '1023 B'], [1024, '1.0 KB'],
    [1536, '1.5 KB'], [5 * 1024 ** 3, '5.0 GB'], [3 * 1024 ** 5, '3072.0 TB'],
  ])('%s → %s', (n, expected) => expect(fmtBytes(n)).toBe(expected))
})

describe('terminal', () => {
  it('treats finished jobs as terminal', () => {
    expect(['Succeeded', 'PartiallySucceeded', 'Failed', 'Cancelled'].every((s) => terminal(s as never))).toBe(true)
    expect(['Queued', 'Running'].some((s) => terminal(s as never))).toBe(false)
  })
})

describe('mix', () => {
  it('blends two colours by weight', () => {
    expect(mix('#ffffff', '#000000', 1)).toBe('#ffffff')
    expect(mix('#ffffff', '#000000', 0)).toBe('#000000')
    expect(mix('#ff0000', '#0000ff', 0.5)).toBe('#800080')
  })
})
