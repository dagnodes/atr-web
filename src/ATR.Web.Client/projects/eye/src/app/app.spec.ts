import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { SessionState } from '@dagnodes/atr-web-platform';
import { App } from './app';

@Component({ template: '' })
class Blank {}

describe('App', () => {
  let fixture: ComponentFixture<App>;
  let backend: HttpTestingController;
  let router: Router;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [App],
      providers: [
        provideRouter([
          { path: '', component: Blank },
          { path: 'sign-in', component: Blank },
        ]),
        provideHttpClient(),
        provideHttpClientTesting(),
      ],
    }).compileComponents();
    backend = TestBed.inject(HttpTestingController);
    router = TestBed.inject(Router);
    fixture = TestBed.createComponent(App);
    await router.navigateByUrl('/');
    await fixture.whenStable();
  });

  afterEach(() => backend.verify());

  const signOut = () =>
    (fixture.nativeElement as HTMLElement).querySelector<HTMLButtonElement>('header button');

  it('renders the shell heading', () => {
    const compiled = fixture.nativeElement as HTMLElement;
    expect(compiled.querySelector('h1')?.textContent).toContain('ATR Web');
  });

  it('signs out and opens the key page once the service expired the cookie', async () => {
    signOut()?.click();
    const request = backend.expectOne('/api/session');
    expect(request.request.method).toBe('DELETE');
    request.flush({ result: {} });
    await fixture.whenStable();
    expect(router.url).toBe('/sign-in');
    expect(signOut()).toBeNull();
  });

  it("ends the page's requests before it asks the service to sign out", async () => {
    let left = false;
    const leaving = TestBed.inject(SessionState).leaving;
    leaving.subscribe((value) => {
      if (value) {
        left = true;
        backend.expectNone('/api/session');
      }
    });
    signOut()?.click();
    expect(left).toBe(true);
    backend.expectOne('/api/session').flush({ result: {} });
    await fixture.whenStable();
    expect(leaving.value).toBe(false);
  });

  it('sends one sign-out while its answer is pending, and disables the button', async () => {
    signOut()?.click();
    signOut()?.click();
    await fixture.whenStable();
    expect(signOut()?.disabled).toBe(true);
    backend.expectOne('/api/session').flush({ result: {} });
    await fixture.whenStable();
  });

  it('stays and says so when the sign-out is refused, since the cookie is still valid', async () => {
    signOut()?.click();
    backend
      .expectOne('/api/session')
      .flush({ responseStatus: { errorCode: 'Forbidden' } }, { status: 403, statusText: 'X' });
    await fixture.whenStable();
    const alert = (fixture.nativeElement as HTMLElement).querySelector('header [role=alert]');
    expect(router.url).toBe('/');
    expect(alert?.textContent).toContain('the session is still open');
    expect(signOut()?.disabled).toBe(false);

    signOut()?.click();
    backend.expectOne('/api/session').flush({ result: {} });
    await fixture.whenStable();
    expect(router.url).toBe('/sign-in');
  });
});
