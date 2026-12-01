import { afterEach, describe, expect, it, vi } from 'vitest'
import { cleanup, fireEvent, render, screen } from '@testing-library/react'
import { FluentProvider, webLightTheme } from '@fluentui/react-components'
import { DomainMapField } from './DomainMapField'

const renderField = (props: Partial<Parameters<typeof DomainMapField>[0]> = {}) =>
  render(<FluentProvider theme={webLightTheme}><DomainMapField value="" onChange={() => {}} {...props} /></FluentProvider>)

afterEach(cleanup)

describe('DomainMapField', () => {
  it('reports each change', () => {
    const onChange = vi.fn()
    renderField({ onChange })
    fireEvent.change(screen.getByRole('textbox'), { target: { value: 'a.com = b.com' } })
    expect(onChange).toHaveBeenCalledWith('a.com = b.com')
  })

  it('shows an error for a malformed line', () => {
    renderField({ value: 'contoso.com' })
    expect(screen.getByText(/Use one "old.com = new.com" per line/)).toBeTruthy()
  })

  it('mentions the automatic mapping between two different onmicrosoft.com domains', () => {
    renderField({ sourceDomain: 'contoso.onmicrosoft.com', targetDomain: 'contosonew.onmicrosoft.com' })
    expect(screen.getByText(/contoso\.onmicrosoft\.com → contosonew\.onmicrosoft\.com is mapped automatically/)).toBeTruthy()
  })

  it('says nothing about automatic mapping within one tenant', () => {
    renderField({ sourceDomain: 'contoso.onmicrosoft.com', targetDomain: 'contoso.onmicrosoft.com' })
    expect(screen.queryByText(/mapped automatically/)).toBeNull()
  })
})
