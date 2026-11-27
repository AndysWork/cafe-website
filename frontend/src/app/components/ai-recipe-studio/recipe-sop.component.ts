import { CommonModule } from '@angular/common';
import { Component, ElementRef, EventEmitter, Input, OnChanges, OnDestroy, Output, ViewChild, inject } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { HttpErrorResponse } from '@angular/common/http';
import { Subject, finalize, takeUntil } from 'rxjs';
import { AiRecipeSession, AiRecipeStudioService, RecipeSop, RecipeSopRequest } from '../../services/ai-recipe-studio.service';
import { UIStore } from '../../store/ui.store';

@Component({
  selector: 'app-recipe-sop',
  standalone: true,
  imports: [CommonModule, FormsModule],
  templateUrl: './recipe-sop.component.html',
  styleUrls: ['./recipe-sop.component.scss']
})
export class RecipeSopComponent implements OnChanges, OnDestroy {
  @Input({ required: true }) session!: AiRecipeSession;
  @Input() configured = false;
  @Input() disabled = false;
  @Input() model = 'gpt-6.1-terra';
  @Output() sopSaved = new EventEmitter<RecipeSop>();
  @ViewChild('sopDocument') documentElement?: ElementRef<HTMLElement>;
  @ViewChild('dialog') dialog?: ElementRef<HTMLElement>;
  @ViewChild('openButton') openButton?: ElementRef<HTMLButtonElement>;

  private readonly api = inject(AiRecipeStudioService);
  private readonly ui = inject(UIStore);
  private readonly cancel$ = new Subject<void>();
  private sessionId = '';
  sop: RecipeSop | null = null;
  settings: RecipeSopRequest = this.emptySettings();
  opened = false;
  editing = true;
  busy = false;
  error: string | null = null;

  ngOnChanges(): void {
    if (this.session.id !== this.sessionId) {
      this.cancel$.next();
      this.sessionId = this.session.id;
      this.opened = false;
      this.error = null;
      this.sop = this.session.sop ?? null;
      this.settings = this.sop ? { ...this.sop.settings } : this.emptySettings();
    } else if (this.session.sop) {
      this.sop = this.session.sop;
    }
  }

  ngOnDestroy(): void {
    this.cancel$.next();
    this.cancel$.complete();
  }

  private emptySettings(): RecipeSopRequest {
    return {
      maxPrepMinutes: this.session?.request.maxPrepMinutes ?? 0,
      cookingMethod: this.session?.request.cookingMethod ?? '',
      ovenTemperatureCelsius: null, ovenMode: null, ovenPreheatMinutes: null, ovenCookingMinutes: null
    };
  }

  get requiresOven(): boolean {
    return this.settings.cookingMethod.toLowerCase().includes('oven') ||
      this.session.recipe.steps.some(step => step.toLowerCase().includes('oven'));
  }

  get validationError(): string | null {
    if (!Number.isInteger(this.settings.maxPrepMinutes) || this.settings.maxPrepMinutes < 1 ||
        this.settings.maxPrepMinutes > 120 || this.settings.maxPrepMinutes < this.session.recipe.preparationMinutes) {
      return 'Enter a maximum prep time (1–120 minutes) that covers this recipe.';
    }
    if (this.session.request.maxPrepMinutes > 0 && this.settings.maxPrepMinutes !== this.session.request.maxPrepMinutes) {
      return 'Keep the original maximum preparation time.';
    }
    if (!this.settings.cookingMethod.trim() || this.settings.cookingMethod.length > 60 ||
        (this.session.request.cookingMethod && this.settings.cookingMethod !== this.session.request.cookingMethod)) {
      return 'Keep the original cooking method, or enter it if missing.';
    }
    if (this.requiresOven) {
      const { ovenTemperatureCelsius: temperature, ovenMode: mode,
        ovenPreheatMinutes: preheat, ovenCookingMinutes: cooking } = this.settings;
      if (temperature == null || !Number.isFinite(temperature) || temperature < 30 || temperature > 350 ||
          !mode || !['Convection', 'Conventional', 'Grill'].includes(mode) ||
          preheat == null || !Number.isInteger(preheat) || preheat < 0 ||
          cooking == null || !Number.isInteger(cooking) || cooking <= 0) {
        return 'Enter the confirmed oven temperature, mode, preheat time (0 if none) and cooking time.';
      }
      if (preheat + cooking > this.settings.maxPrepMinutes) {
        return 'Oven preheat and cooking time must fit within the maximum prep time.';
      }
    }
    return null;
  }

  open(): void {
    this.opened = true;
    this.editing = !this.sop;
    this.error = null;
    setTimeout(() => this.dialog?.nativeElement.focus());
  }

  close(): void {
    if (this.busy) return;
    this.opened = false;
    this.openButton?.nativeElement.focus();
  }

  keepFocus(event: KeyboardEvent): void {
    if (event.key === 'Escape') {
      event.preventDefault();
      this.close();
    }
    if (event.key !== 'Tab') return;
    const elements = this.dialog?.nativeElement.querySelectorAll<HTMLElement>(
      'button:not(:disabled), input:not(:disabled), select:not(:disabled)');
    if (!elements?.length) {
      event.preventDefault();
      return;
    }
    const first = elements[0];
    const last = elements[elements.length - 1];
    if (event.shiftKey && (document.activeElement === first || document.activeElement === this.dialog?.nativeElement)) {
      event.preventDefault();
      last.focus();
    } else if (!event.shiftKey && document.activeElement === last) {
      event.preventDefault();
      first.focus();
    }
  }

  generate(): void {
    if (this.busy || !this.configured) return;
    this.error = this.validationError;
    if (this.error) return;
    const request = { ...this.settings };
    if (!this.requiresOven) {
      request.ovenTemperatureCelsius = request.ovenMode = request.ovenPreheatMinutes = request.ovenCookingMinutes = null;
    }
    this.busy = true;
    this.api.generateSop(this.session.id, request)
      .pipe(takeUntil(this.cancel$), finalize(() => { this.busy = false; }))
      .subscribe({
        next: sop => {
          this.sop = sop;
          this.settings = { ...sop.settings };
          this.editing = false;
          this.dialog?.nativeElement.focus();
          this.sopSaved.emit(sop);
          this.ui.success('English and Bengali SOP saved. Recipe and menu prices are unchanged.');
        },
        error: (error: unknown) => {
          console.error('Recipe SOP generation failed', error);
          const message = error instanceof HttpErrorResponse && typeof error.error?.error === 'string'
            ? error.error.error : 'Unable to generate the SOP. Check the API and OpenAI configuration.';
          this.error = message;
          this.ui.error(message);
        }
      });
  }

  async print(): Promise<void> {
    const source = this.documentElement?.nativeElement;
    if (!source || !this.sop) return;
    const preview = window.open('', '_blank');
    if (!preview) {
      this.ui.error('Allow pop-ups to print or save this SOP as PDF.');
      return;
    }
    preview.opener = null;
    preview.document.title = `${this.sop.recipeNameEnglish} - English & Bengali SOP`;
    preview.document.documentElement.lang = 'en';
    const style = preview.document.createElement('style');
    style.textContent = `
      @page { size: A4; margin: 12mm; }
      body { color: #111; font: 11pt 'Nirmala UI', 'Vrinda', sans-serif; margin: 0; }
      h1 { font-size: 19pt; margin-bottom: 4mm; } h2 { font-size: 14pt; margin-top: 7mm; }
      .language-pair { display: grid; grid-template-columns: 1fr 1fr; gap: 6mm; }
      p { white-space: pre-wrap; overflow-wrap: anywhere; margin: 2mm 0; }
      table { width: 100%; border-collapse: collapse; table-layout: fixed; }
      th, td { border: 1px solid #aaa; padding: 2mm; text-align: left; overflow-wrap: anywhere; }
      th:last-child, td:last-child { width: 18%; } thead { display: table-header-group; }
      tr, li, .oven-settings { break-inside: avoid; } li { margin-bottom: 4mm; }
      .review-note { margin-top: 7mm; padding-top: 3mm; border-top: 1px solid #aaa; font-size: 9pt; }
      .document-meta { font-size: 9pt; }`;
    preview.document.head.appendChild(style);
    preview.document.body.appendChild(source.cloneNode(true));
    await preview.document.fonts.ready;
    if (preview.closed) return;
    preview.addEventListener('afterprint', () => preview.close(), { once: true });
    preview.focus();
    preview.print();
  }
}
