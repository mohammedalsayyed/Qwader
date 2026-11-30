import { z } from 'zod';
import { toAsciiDigits } from './arabic';

/** Parses user-typed numbers: Arabic-Indic digits, Arabic decimal separator, thousands commas. Blank → undefined. */
export function parseNumber(value: unknown): number | undefined {
  if (typeof value === 'number') return Number.isFinite(value) ? value : undefined;
  if (typeof value !== 'string') return undefined;
  const cleaned = toAsciiDigits(value.trim()).replace(/٫/g, '.').replace(/[,٬\s]/g, '');
  if (cleaned === '') return undefined;
  const n = Number(cleaned);
  return Number.isFinite(n) ? n : Number.NaN;
}

/**
 * What a number field keeps while typing: digits (Latin or Arabic), thousands commas, one decimal point and a leading
 * minus. Letters and a second point never reach the field, so «abc-12.5.5» becomes «-12.55».
 */
export function cleanNumberInput(value: string): string {
  let out = '';
  let point = false;
  for (const c of value) {
    if (/[0-9٠-٩۰-۹,٬]/.test(c)) out += c;
    else if ((c === '.' || c === '٫') && !point) {
      out += c;
      point = true;
    } else if (c === '-' && out === '') out += c;
  }
  return out;
}

const invalid = 'أدخل رقمًا صحيحًا';

/** Required non-negative number field for zod schemas (accepts the raw input string). */
export const zAmount = (required = 'هذا الحقل مطلوب') =>
  z.preprocess(parseNumber, z.number({ required_error: required, invalid_type_error: invalid }).refine((n) => !Number.isNaN(n), invalid).refine((n) => n >= 0, 'لا يمكن أن تكون القيمة سالبة'));

/** Optional non-negative number (blank allowed). */
export const zOptionalAmount = () =>
  z.preprocess(parseNumber, z.number({ invalid_type_error: invalid }).refine((n) => !Number.isNaN(n), invalid).refine((n) => n >= 0, 'لا يمكن أن تكون القيمة سالبة').optional());

export const zPositive = (required = 'هذا الحقل مطلوب') =>
  z.preprocess(parseNumber, z.number({ required_error: required, invalid_type_error: invalid }).refine((n) => !Number.isNaN(n), invalid).refine((n) => n > 0, 'يجب أن تكون القيمة أكبر من صفر'));

export const round2 = (n: number) => Math.round((n + Number.EPSILON) * 100) / 100;

/** Quantities have three decimals: 2.735 − 2 is 0.735, not the 0.7349999999999999 the computer makes of it. */
export const round3 = (n: number) => Math.round((n + Number.EPSILON) * 1000) / 1000;

/** Mirrors CostMath.SuggestPrice on the server: cost × (1 + margin%), rounded up to the next half shekel. */
export function suggestPrice(cost: number, marginPercent: number): number {
  if (!(cost > 0)) return 0;
  return Math.ceil(cost * (1 + marginPercent / 100) * 2) / 2;
}
