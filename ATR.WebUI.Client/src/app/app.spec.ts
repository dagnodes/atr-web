import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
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

  it.each([
    ['the service expired the cookie', 200],
    ['the request failed', 403],
  ])('signs out and opens the key page when %s', async (_, status) => {
    signOut()?.click();
    const request = backend.expectOne('/api/session');
    expect(request.request.method).toBe('DELETE');
    request.flush(
      status === 200 ? { result: {} } : { responseStatus: { errorCode: 'Forbidden' } },
      {
        status,
        statusText: 'X',
      },
    );
    await fixture.whenStable();
    expect(router.url).toBe('/sign-in');
    expect(signOut()).toBeNull();
  });
});
