import { Component, RendererFactory2 } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { ɵDomRendererFactory2 as DomRendererFactory2 } from '@angular/platform-browser';
import { LegacyTextRendererFactory } from './legacy-text-renderer';

@Component({
  standalone: true,
  template: `
    <p [title]="label" [attr.aria-label]="label">{{ label }}</p>
    <select><option [value]="label">{{ label }}</option></select>
    <input [value]="label" [placeholder]="label">
    <a [href]="url">Link</a>
  `
})
class TestComponent {
  label = 'Tea &amp;amp; Coffee';
  url = 'https://example.test/?a=1&amp;b=2';
}

describe('legacy text renderer', () => {
  beforeEach(() => {
    TestBed.configureTestingModule({
      imports: [TestComponent],
      providers: [{
        provide: RendererFactory2,
        useFactory: (renderer: DomRendererFactory2) => new LegacyTextRendererFactory(renderer),
        deps: [DomRendererFactory2]
      }]
    });
  });

  it('decodes visible text and accessible labels without changing bound values or links', () => {
    const fixture = TestBed.createComponent(TestComponent);
    fixture.detectChanges();
    const root: HTMLElement = fixture.nativeElement;
    const paragraph = root.querySelector('p')!;
    const option = root.querySelector('option')!;
    const input = root.querySelector('input')!;

    expect(paragraph.textContent).toBe('Tea & Coffee');
    expect(paragraph.title).toBe('Tea & Coffee');
    expect(paragraph.getAttribute('aria-label')).toBe('Tea & Coffee');
    expect(option.textContent).toBe('Tea & Coffee');
    expect(option.value).toBe('Tea &amp;amp; Coffee');
    expect(input.value).toBe('Tea &amp;amp; Coffee');
    expect(input.placeholder).toBe('Tea & Coffee');
    expect(root.querySelector('a')!.getAttribute('href')).toBe('https://example.test/?a=1&amp;b=2');
    expect(fixture.componentInstance.label).toBe('Tea &amp;amp; Coffee');

    fixture.componentInstance.label = 'Bread &amp; butter';
    fixture.detectChanges();
    expect(paragraph.textContent).toBe('Bread & butter');
  });

  it('does not interpret decoded text as markup or decode unrelated entities', () => {
    const fixture = TestBed.createComponent(TestComponent);
    fixture.componentInstance.label = '&lt;img src=x&gt; &amp; tea';
    fixture.detectChanges();
    const paragraph: HTMLElement = fixture.nativeElement.querySelector('p');
    expect(paragraph.textContent).toBe('&lt;img src=x&gt; & tea');
    expect(paragraph.querySelector('img')).toBeNull();
  });
});
