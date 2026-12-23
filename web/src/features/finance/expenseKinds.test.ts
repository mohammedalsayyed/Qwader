import { describe, expect, it } from 'vitest';
import { defaultPicked, expenseFilter, kindsOf, pageKindOf } from './expenseKinds';

const all = [
  { id: 1, name: 'ايجار المحلات' },
  { id: 2, name: 'الكهرباء' },
  { id: 3, name: 'الصيانة' },
  { id: 4, name: 'الإيجار' },
  { id: 5, name: 'أكل' },
];

describe('expense pages', () => {
  it('know the rent and the maintenance by their names', () => {
    expect(['ايجار المحلات', 'الإيجار', 'إيجار مخزن', 'الصيانة', 'صيانة الأجهزة', 'الكهرباء'].map(pageKindOf))
      .toEqual(['rent', 'rent', 'rent', 'maintenance', 'maintenance', null]);
  });

  it('open «المصروفات» on every kind but the rent and the maintenance', () => {
    expect(defaultPicked(undefined, all)).toEqual([2, 5]);
    expect(expenseFilter(undefined, all, [2, 5])).toEqual({ excludeCategoryIds: '1,3,4' });
  });

  it('filter «المصروفات» by the kinds picked, or not at all when every one is', () => {
    expect(expenseFilter(undefined, all, [2])).toEqual({ categoryIds: '2' });
    expect(expenseFilter(undefined, all, [2, 5, 3])).toEqual({ categoryIds: '2,5,3' });
    expect(expenseFilter(undefined, all, [1, 2, 3, 4, 5])).toEqual({});
    expect(expenseFilter(undefined, all, [])).toEqual({ categoryIds: '' });
  });

  it('show the rent page all its kinds, and only them', () => {
    expect(kindsOf('rent', all).map((c) => c.id)).toEqual([1, 4]);
    expect(defaultPicked('rent', all)).toEqual([1, 4]);
    expect(expenseFilter('rent', all, [1, 4])).toEqual({ categoryIds: '1,4' });
    expect(expenseFilter('maintenance', all, defaultPicked('maintenance', all))).toEqual({ categoryIds: '3' });
  });

  it('show nothing on a page whose kind the store does not have', () => {
    const none = all.filter((c) => c.id !== 3);
    expect(defaultPicked('maintenance', none)).toEqual([]);
    expect(expenseFilter('maintenance', none, [])).toEqual({ categoryIds: '' });
    // Without any rent or maintenance kind, «المصروفات» is every kind: no filter.
    expect(expenseFilter(undefined, [all[1], all[4]], [2, 5])).toEqual({});
  });
});
