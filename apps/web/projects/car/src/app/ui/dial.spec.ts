import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { SERVICES } from '../data/services';
import { Dial } from './dial';

async function render(): Promise<HTMLElement> {
  TestBed.configureTestingModule({ providers: [provideRouter([])] });
  const fixture = TestBed.createComponent(Dial);
  await fixture.whenStable();
  return fixture.nativeElement as HTMLElement;
}

describe('Dial', () => {
  it('is plain SVG with one arc for each service, so it is whole in the prerendered HTML', async () => {
    const root = await render();
    expect(root.querySelector('svg.dial')).not.toBeNull();
    const arcs = [...root.querySelectorAll('path.dial-arc')];
    expect(arcs.length).toBe(SERVICES.length);
    expect(arcs.map((arc) => arc.getAttribute('data-tone'))).toEqual(['0', '1', '2', '3']);
    for (const arc of arcs) {
      expect(arc.getAttribute('d')).toMatch(/^M-?\d+\.\d\d -?\d+\.\d\d A380 380 0 0 1 -?\d+\.\d\d -?\d+\.\d\d$/);
    }
  });

  it('draws the inner ring as an arc of the same sweep, so nothing is drawn below the dial\'s 500 units', async () => {
    const root = await render();
    const ring = root.querySelector('path.dial-ring')!;
    expect(ring.getAttribute('d')).toMatch(/^M-?\d+\.\d\d -?\d+\.\d\d A300 300 0 1 1 -?\d+\.\d\d -?\d+\.\d\d$/);
    expect(root.querySelector('circle.dial-ring')).toBeNull();
    for (const circle of root.querySelectorAll('circle')) {
      expect(Number(circle.getAttribute('cy')) + Number(circle.getAttribute('r'))).toBeLessThanOrEqual(500);
    }
  });

  it('has a tick every 4 degrees along the sweep, a major one in every fifth, and one needle', async () => {
    const root = await render();
    expect(root.querySelectorAll('line.dial-tick').length).toBe(51);
    expect(root.querySelectorAll('line.dial-tick.major').length).toBe(11);
    expect(root.querySelectorAll('g.dial-needle').length).toBe(1);
  });

  it('links each label to its service page, with the service\'s dial name and its lines', async () => {
    const root = await render();
    const labels = [...root.querySelectorAll('a.dial-label')];
    expect(labels.map((a) => a.getAttribute('href'))).toEqual(SERVICES.map((s) => s.path));
    labels.forEach((label, index) => {
      const texts = [...label.querySelectorAll('text')].map((t) => t.textContent);
      expect(texts).toEqual([SERVICES[index].dial.name, ...SERVICES[index].dial.lines]);
    });
  });

  it('gives each label one target box that holds all its text, so a click between two lines still opens the page', async () => {
    const root = await render();
    for (const label of root.querySelectorAll('a.dial-label')) {
      const rect = label.querySelector('rect.dial-hit')!;
      const left = Number(rect.getAttribute('x'));
      const right = left + Number(rect.getAttribute('width'));
      const top = Number(rect.getAttribute('y'));
      const bottom = top + Number(rect.getAttribute('height'));
      const first = label.querySelector('text')!;
      const x = Number(first.getAttribute('x'));
      const y = Number(first.getAttribute('y'));
      expect(x).toBeGreaterThan(left);
      expect(x).toBeLessThan(right);
      expect(y - 24).toBeGreaterThanOrEqual(top);
      const last = [...label.querySelectorAll('text')].at(-1)!;
      expect(Number(last.getAttribute('y')) + 6).toBeLessThanOrEqual(bottom);
    }
  });

  it('keeps the shapes out of the accessibility tree and gives the svg no role that would hide its links', async () => {
    const root = await render();
    const svg = root.querySelector('svg.dial')!;
    expect(svg.getAttribute('role')).toBeNull();
    expect(svg.querySelectorAll('g[aria-hidden="true"]').length).toBeGreaterThan(0);
  });
});
