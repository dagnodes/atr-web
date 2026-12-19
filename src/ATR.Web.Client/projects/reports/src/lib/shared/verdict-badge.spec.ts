import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { AtrReportVerdict } from '../../api/models';
import { VerdictBadge } from './verdict-badge';

@Component({
  imports: [VerdictBadge],
  template: `<app-verdict-badge [verdict]="verdict()" />`,
})
class Host {
  readonly verdict = signal('clean' as AtrReportVerdict);
}

const BASE = 'inline-block rounded px-2 py-0.5 text-xs font-medium';
const UNKNOWN_STYLE = 'border border-slate-400 bg-white text-slate-700';

describe('VerdictBadge', () => {
  async function badge(verdict: string) {
    const fixture = TestBed.createComponent(Host);
    // The type is the generated union; the value is whatever token the service sent.
    fixture.componentInstance.verdict.set(verdict as AtrReportVerdict);
    await fixture.whenStable();
    return (fixture.nativeElement as HTMLElement).querySelector('span')!;
  }

  it.each([
    ['clean', 'Clean', 'bg-emerald-100'],
    ['attention', 'Needs attention', 'bg-amber-100'],
    ['unreadable', 'Unreadable', 'bg-rose-100'],
    ['usageError', 'Usage error', 'bg-rose-100'],
    ['failed', 'Failed', 'bg-rose-100'],
    ['notCollected', 'Not collected', 'bg-slate-100'],
    ['malformed', 'Malformed', 'bg-violet-100'],
  ])('shows %s as %s in its colour', async (verdict, label, style) => {
    const span = await badge(verdict);
    expect(span.textContent).toBe(label);
    expect(span.className).toContain(style);
    expect(span.className).not.toContain('border-slate-400');
  });

  // A token of a newer service, the earlier spelling of one this client has, and what every object inherits.
  it.each([
    'degraded',
    'usage-error',
    'Clean',
    '',
    'constructor',
    '__proto__',
    'toString',
    'valueOf',
  ])('shows the token "%s" as an unknown verdict in no verdict\'s colour', async (verdict) => {
    const span = await badge(verdict);
    expect(span.textContent).toBe(`Unknown verdict: ${verdict}`);
    // The badge's own classes and the unknown style's, and no other: none of a verdict's colours.
    expect([...span.classList].sort()).toEqual(`${BASE} ${UNKNOWN_STYLE}`.split(' ').sort());
  });

  it('shows a verdict that is an array of one token as unknown, not as that token', async () => {
    const fixture = TestBed.createComponent(Host);
    fixture.componentInstance.verdict.set(['clean'] as unknown as AtrReportVerdict);
    await fixture.whenStable();
    const span = (fixture.nativeElement as HTMLElement).querySelector('span')!;
    expect(span.textContent).toBe('Unknown verdict: clean');
    expect(span.className).toContain('border-slate-400');
    expect(span.className).not.toContain('bg-emerald-100');
  });

  it('moves from a verdict to an unknown one and back without keeping a class of the other', async () => {
    const fixture = TestBed.createComponent(Host);
    await fixture.whenStable();
    const span = (fixture.nativeElement as HTMLElement).querySelector('span')!;
    expect(span.className).toContain('bg-emerald-100');

    fixture.componentInstance.verdict.set('degraded' as AtrReportVerdict);
    await fixture.whenStable();
    expect(span.className).not.toContain('bg-emerald-100');
    expect(span.className).toContain('border-slate-400');

    fixture.componentInstance.verdict.set('clean');
    await fixture.whenStable();
    expect(span.textContent).toBe('Clean');
    expect(span.className).not.toContain('border-slate-400');
  });
});
