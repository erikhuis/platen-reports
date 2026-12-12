import { describe, expect, it } from 'vitest';
import { DESIGNER_LOCALES, DESIGNER_MESSAGES } from './index';

/** Every string value in a bundle, with its dotted key. */
function entries(bundle: Record<string, unknown>, prefix = ''): Array<[string, string]> {
  return Object.entries(bundle).flatMap(([key, value]) =>
    typeof value === 'string'
      ? [[`${prefix}${key}`, value] as [string, string]]
      : entries(value as Record<string, unknown>, `${prefix}${key}.`));
}

describe('designer messages', () => {
  // #21 — the engine has no tenancy (see IReportOverlayStore), so the wording a host shows its
  // users must not name one. Hosts that do have tenants override these values in their own
  // translator. Keys keep their historical names so existing host translations still resolve.
  const tenancyWords = /\b(tenant|mandant|mandanten|huurder|inquilino)/i;

  it.each(DESIGNER_LOCALES)('%s names no tenancy concept in its wording', (locale) => {
    const offenders = entries(DESIGNER_MESSAGES[locale]!).filter(([, value]) => tenancyWords.test(value));
    expect(offenders).toEqual([]);
  });

  it.each(DESIGNER_LOCALES)('%s has the same keys as en', (locale) => {
    const keys = (l: string) => entries(DESIGNER_MESSAGES[l]!).map(([k]) => k).sort();
    expect(keys(locale)).toEqual(keys('en'));
  });
});
