import { render, screen } from '@testing-library/react';
import { createTheme, ThemeProvider } from '@mui/material/styles';
import { describe, expect, it } from 'vitest';
import LangText from './LangText';
import { DesignerTestProvider } from './test/harness';

/** A host theme like AssetWorld's, where every TextField carries a dense margin by default. */
const denseTheme = createTheme({
  components: { MuiTextField: { defaultProps: { size: 'small', margin: 'dense' } } },
});

function renderLangText(multiline = false) {
  render(
    <ThemeProvider theme={denseTheme}>
      <DesignerTestProvider>
        <LangText value={{ en: 'Purchase value' }} lang="en" label="Header" multiline={multiline} onChange={() => {}} />
      </DesignerTestProvider>
    </ThemeProvider>,
  );
  const field = screen.getByRole('textbox', { name: 'Header' }).closest('.MuiTextField-root')!;
  return { field, row: field.parentElement! };
}

describe('LangText translation button alignment', () => {
  it('ignores a dense margin from the host theme and stretches the button to the field', () => {
    const { field, row } = renderLangText();
    expect(field).not.toHaveClass('MuiFormControl-marginDense');
    expect(row).toHaveStyle({ alignItems: 'stretch' });
    expect(screen.getByRole('button').parentElement).toHaveStyle({ display: 'flex' });
  });

  it('keeps the button at the top of a multiline field', () => {
    const { row } = renderLangText(true);
    expect(row).toHaveStyle({ alignItems: 'flex-start' });
  });
});
