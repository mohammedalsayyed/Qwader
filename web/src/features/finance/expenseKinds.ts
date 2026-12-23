/**
 * «مصروفات الإيجار» and «مصروفات الصيانة» have their own pages in the menu; «المصروفات» shows every other kind unless asked.
 * A kind belongs to them by its name, as the store wrote it («الإيجار», «ايجار المحلات», «الصيانة», «صيانة الأجهزة»…).
 */
export type ExpensePageKind = 'rent' | 'maintenance';

const NAMES: Record<ExpensePageKind, RegExp> = {
  rent: /[اإأآ]يجار/,
  maintenance: /صيان/,
};

export const PAGE_TITLES: Record<ExpensePageKind, string> = { rent: 'مصروفات الإيجار', maintenance: 'مصروفات الصيانة' };

export function pageKindOf(name: string): ExpensePageKind | null {
  return (Object.keys(NAMES) as ExpensePageKind[]).find((k) => NAMES[k].test(name)) ?? null;
}

interface Kind {
  id: number;
  name: string;
}

/** The kinds a page lists: its own (rent, maintenance), or all of them on «المصروفات». */
export function kindsOf(page: ExpensePageKind | undefined, all: Kind[]): Kind[] {
  return page ? all.filter((c) => pageKindOf(c.name) === page) : all;
}

/** What is ticked when a page opens: all its kinds; on «المصروفات», all but the rent and the maintenance. */
export function defaultPicked(page: ExpensePageKind | undefined, all: Kind[]): number[] {
  return kindsOf(page, all).filter((c) => page || !pageKindOf(c.name)).map((c) => c.id);
}

/**
 * The list's filter for what is ticked. «المصروفات» as it opens is «everything but the rent and the maintenance» (so a kind
 * switched off later, not in the list of kinds any more, still shows); everything ticked there is no filter at all.
 */
export function expenseFilter(page: ExpensePageKind | undefined, all: Kind[], picked: number[]): { categoryIds?: string; excludeCategoryIds?: string } {
  const set = new Set(picked);
  if (!page) {
    if (all.every((c) => set.has(c.id))) return {};
    const others = all.filter((c) => !pageKindOf(c.name));
    const special = all.filter((c) => pageKindOf(c.name));
    if (special.length > 0 && others.every((c) => set.has(c.id)) && special.every((c) => !set.has(c.id)))
      return { excludeCategoryIds: special.map((c) => c.id).join(',') };
  }
  return { categoryIds: picked.join(',') };
}
