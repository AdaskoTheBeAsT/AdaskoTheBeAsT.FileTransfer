import { TestBed } from '@angular/core/testing';
import { AppComponent } from './app.component';

describe('AppComponent (ui-split)', () => {
  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [AppComponent],
    }).compileComponents();
  });

  it('renders the Split view FileTransfer workbench', () => {
    const fixture = TestBed.createComponent(AppComponent);
    fixture.detectChanges();
    const compiled = fixture.nativeElement as HTMLElement;
    expect(fixture.componentInstance.title).toBe('ui-split');
    expect(compiled.querySelector('h1')?.textContent).toContain('Split view');
  });
});
