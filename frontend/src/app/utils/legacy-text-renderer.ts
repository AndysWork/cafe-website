import { Renderer2, RendererFactory2, RendererType2 } from '@angular/core';

const textProperties = new Set(['title', 'alt', 'placeholder', 'textContent', 'innerText',
  'ariaLabel', 'ariaDescription', 'ariaValueText']);
const textAttributes = new Set(['title', 'alt', 'placeholder', 'aria-label', 'aria-description', 'aria-valuetext']);

function decodeLegacyAmpersands(value: string): string {
  return value.replace(/&(?:amp;)+/g, '&');
}

/**
 * Decode legacy storage encoding only when writing visible text, never in the
 * model, form values, URLs, identifiers, or HTML markup.
 */
export class LegacyTextRendererFactory implements RendererFactory2 {
  private readonly renderers = new WeakMap<Renderer2, Renderer2>();

  constructor(private readonly delegate: RendererFactory2) {}

  createRenderer(hostElement: unknown, type: RendererType2 | null): Renderer2 {
    const renderer = this.delegate.createRenderer(hostElement, type);
    const existing = this.renderers.get(renderer);
    if (existing) return existing;

    const wrapped = new Proxy(renderer, {
      get(target, property) {
        if (property === 'createText') {
          return (value: string) => target.createText(decodeLegacyAmpersands(value));
        }
        if (property === 'setValue') {
          return (node: Node, value: string) =>
            target.setValue(node, node.nodeType === 3 ? decodeLegacyAmpersands(value) : value);
        }
        if (property === 'setProperty') {
          return (element: unknown, name: string, value: unknown) =>
            target.setProperty(element, name,
              textProperties.has(name) && typeof value === 'string' ? decodeLegacyAmpersands(value) : value);
        }
        if (property === 'setAttribute') {
          return (element: unknown, name: string, value: string, namespace?: string | null) =>
            target.setAttribute(element, name,
              !namespace && textAttributes.has(name) ? decodeLegacyAmpersands(value) : value, namespace);
        }
        const value = Reflect.get(target, property, target);
        return typeof value === 'function' ? value.bind(target) : value;
      }
    });
    this.renderers.set(renderer, wrapped);
    return wrapped;
  }

  begin(): void {
    this.delegate.begin?.();
  }

  end(): void {
    this.delegate.end?.();
  }

  whenRenderingDone(): Promise<void> {
    return this.delegate.whenRenderingDone?.() ?? Promise.resolve();
  }
}
