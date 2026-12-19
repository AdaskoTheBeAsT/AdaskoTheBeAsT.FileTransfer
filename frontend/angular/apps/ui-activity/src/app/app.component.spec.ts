import { TestBed } from '@angular/core/testing';
import { AppComponent } from './app.component';

describe('AppComponent (ui-activity)', () => {
  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [AppComponent],
    }).compileComponents();
  });

  it('renders the Activity feed FileTransfer workbench', () => {
    const fixture = TestBed.createComponent(AppComponent);
    fixture.detectChanges();
    const compiled = fixture.nativeElement as HTMLElement;
    expect(fixture.componentInstance.title).toBe('ui-activity');
    expect(compiled.querySelector('h1')?.textContent).toContain('Activity feed');
  });
});
