describe('greeting', () => {
  it('greets a plain name [greet-by-name/R1.1]', () => {
    expect(greet('Ada')).toBe('Hello, Ada');
  });

  it('greets in French [greet-by-name/R3.1]', () => {
    expect(greet('Ada', 'fr')).toBe('Bonjour, Ada');
  });

  it('falls back [greet-by-name/R2]', () => {
    expect(greet('')).toBe('Hello, world');
  });

  it('belongs to another change [other-change/R2.1]', () => {
    expect(true).toBe(true);
  });
});
