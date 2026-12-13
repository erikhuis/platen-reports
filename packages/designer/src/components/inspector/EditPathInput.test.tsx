import React, { useState } from 'react';
import { fireEvent, render as rtlRender, screen, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { DesignerTestProvider } from '../../test/harness';
import { EditPathInput, type PathOption } from './primitives';

const render = (ui: React.ReactElement) => rtlRender(ui, { wrapper: DesignerTestProvider });

const OPTIONS: PathOption[] = [
  { path: 'asset.status', type: 'string' },
  { path: 'asset.purchaseDate', type: 'date' },
  { path: 'asset.workOrders', type: 'collection' },
  { path: 'asset.workOrders.code', type: 'string' },
];

function Harness({ initial, onChange }: { initial: string; onChange: (v: string) => void }) {
  const [value, setValue] = useState(initial);
  return (
    <EditPathInput
      testId="path"
      value={value}
      options={OPTIONS}
      onChange={(v) => { setValue(v); onChange(v); }}
    />
  );
}

describe('EditPathInput', () => {
  it('lists every field with its type on open, even when a path is already set', () => {
    render(<Harness initial="asset.status" onChange={vi.fn()} />);
    fireEvent.mouseDown(screen.getByTestId('path'));
    const listbox = screen.getByRole('listbox');
    expect(within(listbox).getAllByRole('option')).toHaveLength(4);
    expect(within(listbox).getByText('purchaseDate')).toBeInTheDocument();
    expect(within(listbox).getByText('date')).toBeInTheDocument();
    // Grouped by parent object.
    expect(within(listbox).getByText('asset.workOrders')).toBeInTheDocument();
  });

  it('filters by any part of the path once the author types', () => {
    render(<Harness initial="" onChange={vi.fn()} />);
    const input = screen.getByTestId('path');
    fireEvent.mouseDown(input);
    fireEvent.change(input, { target: { value: 'purch' } });
    const options = within(screen.getByRole('listbox')).getAllByRole('option');
    expect(options).toHaveLength(1);
    expect(options[0]).toHaveTextContent('purchaseDate');
  });

  it('commits the full path when an option is picked, and accepts a free path', () => {
    const onChange = vi.fn();
    render(<Harness initial="" onChange={onChange} />);
    const input = screen.getByTestId('path');
    fireEvent.mouseDown(input);
    fireEvent.click(within(screen.getByRole('listbox')).getByText('purchaseDate'));
    expect(onChange).toHaveBeenLastCalledWith('asset.purchaseDate');

    fireEvent.change(input, { target: { value: 'quantity' } });
    expect(onChange).toHaveBeenLastCalledWith('quantity');
  });

  it('is a plain text field when there are no known paths', () => {
    const onChange = vi.fn();
    render(<EditPathInput testId="path" value="" onChange={onChange} />);
    fireEvent.change(screen.getByTestId('path'), { target: { value: 'x.y' } });
    expect(onChange).toHaveBeenCalledWith('x.y');
    expect(screen.queryByRole('combobox')).not.toBeInTheDocument();
  });
});
