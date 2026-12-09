import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, provideRouter } from '@angular/router';
import { HOLDING_PAGES } from '../data/copy';
import { Holding } from './holding';

async function render(path: string): Promise<HTMLElement> {
  TestBed.configureTestingModule({
    providers: [provideRouter([]), { provide: ActivatedRoute, useValue: { snapshot: { data: { holding: path } } } }],
  });
  const fixture = TestBed.createComponent(Holding);
  await fixture.whenStable();
  return fixture.nativeElement as HTMLElement;
}

describe('Holding', () => {
  for (const page of HOLDING_PAGES) {
    it(`shows ${page.path}: its h1, that the form is not ready (with a visible PLACEHOLDER) and a way back`, async () => {
      const root = await render(page.path);
      expect(root.querySelector('h1')!.textContent).toBe(page.headline);
      expect(root.textContent).toContain('not ready yet');
      expect(root.querySelector('.ph')!.textContent).toBe('PLACEHOLDER');
      expect(root.querySelector('a.btn')!.getAttribute('href')).toBe('/');
      expect(root.querySelector('form')).toBeNull();
    });
  }

  it('refuses a route that names no holding page', async () => {
    await expect(render('nope')).rejects.toThrow(/holding/);
  });
});
