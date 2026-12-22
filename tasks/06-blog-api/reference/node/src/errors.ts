// Error replies of R23. Every one has the body {"errors":{"body":["<message>"]}}.

export class ApiError extends Error {
  readonly status: number;

  constructor(status: number, message: string) {
    super(message);
    this.status = status;
  }
}

export function unauthorized(): ApiError {
  return new ApiError(401, 'unauthorized');
}

export function notFound(): ApiError {
  return new ApiError(404, 'not found');
}

export function forbidden(): ApiError {
  return new ApiError(403, 'forbidden');
}

export function invalid(field: string): ApiError {
  return new ApiError(422, `${field} is invalid`);
}

export function taken(field: string): ApiError {
  return new ApiError(422, `${field} is taken`);
}

export function badCredentials(): ApiError {
  return new ApiError(422, 'email or password is invalid');
}

export function errorBody(message: string): { errors: { body: string[] } } {
  return { errors: { body: [message] } };
}
